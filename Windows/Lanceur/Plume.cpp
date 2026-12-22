// Plume.exe : le programme que Windows lance, en C++ (sans .NET).
//
// - Lancé par l'utilisateur : il démarre .NET et la fenêtre de Plume (Plume.dll), comme le ferait le lanceur standard de .NET.
// - Relancé par le moteur Chromium (--type=renderer, gpu-process, utility…) : il ne charge que le moteur. Avant, chacun de ces
//   processus chargeait aussi .NET, WPF et CefSharp : plusieurs Mo de plus par onglet, par extension et par service.
//
// Côté page, il parle à Plume comme CefSharp.BrowserSubprocess (mêmes messages, mêmes noms) pour les fonctions que Plume
// utilise : CefSharp.PostMessage, EvaluateScriptAsync et les évènements de contexte. Format repris de CefSharp 154 (licence BSD,
// © The CefSharp Authors) : à revoir si CefSharp change de version.

#include <windows.h>
#include <algorithm>
#include <climits>
#include <map>
#include <string>
#include <vector>

#include "include/cef_app.h"
#include "include/cef_parser.h"
#include "include/cef_render_process_handler.h"
#include "include/cef_scheme.h"
#include "include/cef_v8.h"

namespace {

// ───────── Messages de CefSharp ─────────

const char kEvaluateRequest[] = "EvaluateJavascriptRequest";
const char kEvaluateResponse[] = "EvaluateJavascriptDoneResponse";
const char kCallbackRequest[] = "JavascriptCallbackRequest";
const char kCallbackResponse[] = "JavascriptCallbackDoneResponse";
const char kCallbackDestroy[] = "JavascriptCallbackDestroyRequest";
const char kContextCreated[] = "OnContextCreated";
const char kContextReleased[] = "OnContextReleased";
const char kUncaughtException[] = "OnUncaughtException";
const char kMessageReceived[] = "JavascriptMessageReceived";

enum Primitive : unsigned char { kInt64, kTime, kCallback, kBuffer };

template <typename L, typename I>
void SetTagged(const CefRefPtr<L>& list, const I& index, Primitive tag, const void* data, size_t size) {
  std::vector<unsigned char> bytes(size + 1);
  bytes[0] = tag;
  if (size) memcpy(bytes.data() + 1, data, size);
  list->SetBinary(index, CefBinaryValue::Create(bytes.data(), bytes.size()));
}

int64_t GetInt64(const CefRefPtr<CefListValue>& list, size_t index) {
  int64_t value = 0;
  if (auto binary = list->GetBinary(index)) binary->GetData(&value, sizeof(value), 1);
  return value;
}

/// Valeur JavaScript → message. false : boucle (objet qui se contient lui-même).
template <typename L, typename I>
bool Write(const CefRefPtr<CefV8Value>& v, const CefRefPtr<L>& list, const I& index, std::vector<CefRefPtr<CefV8Value>>& seen) {
  if (!v || v->IsNull() || v->IsUndefined()) { list->SetNull(index); return true; }
  if (v->IsBool()) { list->SetBool(index, v->GetBoolValue()); return true; }
  if (v->IsInt()) {
    double d = v->GetDoubleValue();
    if (d < INT_MIN || d > INT_MAX) list->SetDouble(index, d); else list->SetInt(index, v->GetIntValue());
    return true;
  }
  if (v->IsDouble()) { list->SetDouble(index, v->GetDoubleValue()); return true; }
  if (v->IsString()) { list->SetString(index, v->GetStringValue()); return true; }
  if (v->IsDate()) { int64_t t = v->GetDateValue().val; SetTagged(list, index, kTime, &t, sizeof(t)); return true; }
  if (v->IsArrayBuffer()) { SetTagged(list, index, kBuffer, v->GetArrayBufferData(), v->GetArrayBufferByteLength()); return true; }
  if (v->IsFunction() || !v->IsObject()) { list->SetNull(index); return true; }  // Plume ne garde aucune fonction de page

  for (auto& s : seen) if (v->IsSame(s)) return false;
  seen.push_back(v);
  bool ok = true;
  if (v->IsArray()) {
    auto array = CefListValue::Create();
    for (int i = 0, n = v->GetArrayLength(); i < n && ok; i++) ok = Write(v->GetValue(i), array, static_cast<size_t>(i), seen);
    if (ok) list->SetList(index, array);
  } else {
    std::vector<CefString> keys;
    if (v->GetKeys(keys) && !keys.empty()) {
      auto result = CefDictionaryValue::Create();
      for (auto& key : keys) {
        if (!v->HasValue(key) || key.ToString().rfind("__", 0) == 0) continue;
        if (!(ok = Write(v->GetValue(key), result, key, seen))) break;
      }
      if (ok) list->SetDictionary(index, result);
    }
  }
  seen.pop_back();
  return ok;
}

void Write(const CefRefPtr<CefV8Value>& v, const CefRefPtr<CefListValue>& list, size_t index) {
  std::vector<CefRefPtr<CefV8Value>> seen;
  if (!v || !Write(v, list, index, seen)) list->SetNull(index);
}

CefString Describe(const CefRefPtr<CefV8Exception>& e) {
  if (!e) return "Exception occured but the Cef V8 exception is null";
  return CefString(e->GetMessage().ToWString() + L"\n@ " + e->GetScriptResourceName().ToWString() + L":" +
                   std::to_wstring(e->GetLineNumber()) + L":" + std::to_wstring(e->GetStartColumn()));
}

void Reply(const CefRefPtr<CefFrame>& frame, int64_t id, const CefRefPtr<CefV8Value>& result, const CefString* error) {
  if (!frame || !frame->IsValid()) return;
  auto message = CefProcessMessage::Create(kEvaluateResponse);
  auto args = message->GetArgumentList();
  args->SetBool(0, !error);
  SetTagged(args, static_cast<size_t>(1), kInt64, &id, sizeof(id));
  if (error) args->SetString(2, *error); else Write(result, args, 2);
  frame->SendProcessMessage(PID_BROWSER, message);
}

// ───────── Fonctions données aux pages ─────────

class PostMessageHandler : public CefV8Handler {
 public:
  bool Execute(const CefString&, CefRefPtr<CefV8Value>, const CefV8ValueList& arguments, CefRefPtr<CefV8Value>& retval, CefString& exception) override {
    if (arguments.size() != 1) { exception = "Only a single param is accepted"; return true; }
    auto context = CefV8Context::GetCurrentContext();
    auto frame = context ? context->GetFrame() : nullptr;
    if (!frame || !frame->IsValid()) { exception = "Unable to Enter Context"; return true; }
    auto message = CefProcessMessage::Create(kMessageReceived);
    Write(arguments[0], message->GetArgumentList(), 0);
    frame->SendProcessMessage(PID_BROWSER, message);
    retval = CefV8Value::CreateNull();
    return true;
  }
  IMPLEMENT_REFCOUNTING(PostMessageHandler);
};

/// Suite d'une promesse rendue par EvaluateScriptAsync.
class PromiseHandler : public CefV8Handler {
 public:
  PromiseHandler(int64_t id, bool success) : id_(id), success_(success) {}
  bool Execute(const CefString&, CefRefPtr<CefV8Value>, const CefV8ValueList& arguments, CefRefPtr<CefV8Value>&, CefString&) override {
    auto context = CefV8Context::GetCurrentContext();
    if (!context) return true;
    auto value = arguments.empty() ? CefV8Value::CreateUndefined() : arguments[0];
    if (success_) { Reply(context->GetFrame(), id_, value, nullptr); return true; }
    CefString reason;
    if (value->IsString()) reason = value->GetStringValue();
    else if (auto text = context->GetGlobal()->GetValue("String")->ExecuteFunction(nullptr, {value})) reason = text->GetStringValue();
    Reply(context->GetFrame(), id_, nullptr, &reason);
    return true;
  }
 private:
  int64_t id_;
  bool success_;
  IMPLEMENT_REFCOUNTING(PromiseHandler);
};

// ───────── Processus du moteur ─────────

class EngineApp : public CefApp, public CefRenderProcessHandler {
 public:
  explicit EngineApp(bool renderer) : renderer_(renderer) {}
  CefRefPtr<CefRenderProcessHandler> GetRenderProcessHandler() override { return renderer_ ? this : nullptr; }

  // Fichiers d'extension dans les pages des sites : mêmes options que dans Engine.cs (voir ExtensionWar), dans chaque processus
  void OnRegisterCustomSchemes(CefRawPtr<CefSchemeRegistrar> registrar) override {
    registrar->AddCustomScheme("plume-ext", CEF_SCHEME_OPTION_STANDARD | CEF_SCHEME_OPTION_SECURE | CEF_SCHEME_OPTION_CORS_ENABLED |
                                                CEF_SCHEME_OPTION_CSP_BYPASSING | CEF_SCHEME_OPTION_FETCH_ENABLED);
  }

  void OnBrowserCreated(CefRefPtr<CefBrowser> browser, CefRefPtr<CefDictionaryValue> extra) override {
    auto& binding = bindings_[browser->GetIdentifier()];  // sans réglages : ceux par défaut, comme CefSharp
    if (!extra) return;
    if (extra->HasKey("JavascriptBindingApiEnabled")) binding.enabled = extra->GetBool("JavascriptBindingApiEnabled");
    if (extra->HasKey("JavascriptBindingApiHasAllowOrigins") && extra->GetBool("JavascriptBindingApiHasAllowOrigins")) {
      binding.restricted = true;
      if (auto origins = extra->GetList("JavascriptBindingApiAllowOrigins"))
        for (size_t i = 0; i < origins->GetSize(); i++) binding.origins.push_back(origins->GetString(i).ToWString());
    }
    if (extra->HasKey("JsBindingPropertyName") || extra->HasKey("JsBindingPropertyNameCamelCase")) {
      binding.name = extra->GetString("JsBindingPropertyName");
      binding.camelName = extra->GetString("JsBindingPropertyNameCamelCase");
    }
  }

  void OnContextCreated(CefRefPtr<CefBrowser> browser, CefRefPtr<CefFrame> frame, CefRefPtr<CefV8Context> context) override {
    // Seulement le monde de la page (ni les outils de développement, ni les mondes des extensions)
    auto main = frame->GetV8Context();
    if (!main || !main->IsSame(context)) return;
    auto found = bindings_.find(browser->GetIdentifier());
    if (found != bindings_.end() && Allowed(found->second, frame)) {
      auto post = CefV8Value::CreateFunction("PostMessage", new PostMessageHandler());
      auto global = context->GetGlobal();
      auto expose = [&](const CefString& name, const char* function) {
        if (name.empty()) return;
        auto object = CefV8Value::CreateObject(nullptr, nullptr);
        object->SetValue(function, post, V8_PROPERTY_ATTRIBUTE_NONE);
        global->SetValue(name, object, V8_PROPERTY_ATTRIBUTE_READONLY);
      };
      expose(found->second.name, "PostMessage");
      expose(found->second.camelName, "postMessage");
    }
    frame->SendProcessMessage(PID_BROWSER, CefProcessMessage::Create(kContextCreated));
  }

  void OnContextReleased(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, CefRefPtr<CefV8Context>) override {
    frame->SendProcessMessage(PID_BROWSER, CefProcessMessage::Create(kContextReleased));
  }

  void OnUncaughtException(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, CefRefPtr<CefV8Context>, CefRefPtr<CefV8Exception> exception, CefRefPtr<CefV8StackTrace> stack) override {
    auto message = CefProcessMessage::Create(kUncaughtException);
    auto args = message->GetArgumentList();
    args->SetString(0, exception->GetMessage());
    auto frames = CefListValue::Create();
    for (int i = 0; i < stack->GetFrameCount(); i++) {
      auto line = CefListValue::Create();
      auto at = stack->GetFrame(i);
      line->SetString(0, at->GetFunctionName());
      line->SetInt(1, at->GetLineNumber());
      line->SetInt(2, at->GetColumn());
      line->SetString(3, at->GetScriptNameOrSourceURL());
      frames->SetList(i, line);
    }
    args->SetList(1, frames);
    frame->SendProcessMessage(PID_BROWSER, message);
  }

  bool OnProcessMessageReceived(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, CefProcessId, CefRefPtr<CefProcessMessage> message) override {
    auto name = message->GetName().ToString();
    auto args = message->GetArgumentList();
    if (name == kEvaluateRequest) { Evaluate(frame, args); return true; }
    if (name == kCallbackDestroy) return true;
    if (name == kCallbackRequest) {
      // Jamais demandé : aucune fonction de page n'est transmise à Plume. Une réponse quand même, pour ne rien laisser en attente
      auto response = CefProcessMessage::Create(kCallbackResponse);
      int64_t id = GetInt64(args, 0);
      response->GetArgumentList()->SetBool(0, false);
      SetTagged(response->GetArgumentList(), static_cast<size_t>(1), kInt64, &id, sizeof(id));
      response->GetArgumentList()->SetString(2, "Fonction de page indisponible");
      frame->SendProcessMessage(PID_BROWSER, response);
      return true;
    }
    return false;
  }

 private:
  struct Binding {
    bool enabled = true, restricted = false;
    std::vector<std::wstring> origins;
    CefString name = "CefSharp", camelName = "cefSharp";
  };

  static bool Allowed(const Binding& binding, const CefRefPtr<CefFrame>& frame) {
    if (!binding.enabled || !binding.restricted) return binding.enabled;
    CefURLParts parts;
    if (!CefParseURL(frame->GetURL(), parts)) return false;
    auto origin = CefString(&parts.origin).ToWString();
    if (!origin.empty() && origin.back() == L'/') origin.pop_back();
    return std::any_of(binding.origins.begin(), binding.origins.end(), [&](auto& o) { return _wcsicmp(o.c_str(), origin.c_str()) == 0; });
  }

  static void Evaluate(const CefRefPtr<CefFrame>& frame, const CefRefPtr<CefListValue>& args) {
    int64_t id = GetInt64(args, 0);
    auto context = frame && frame->IsValid() ? frame->GetV8Context() : nullptr;
    if (!context || !context->Enter()) {
      CefString error = "Unable to Enter Context";
      Reply(frame, id, nullptr, &error);
      return;
    }
    CefRefPtr<CefV8Value> result;
    CefRefPtr<CefV8Exception> exception;
    if (!context->Eval(args->GetString(1), args->GetString(2), args->GetInt(3), result, exception)) {
      auto error = Describe(exception);
      Reply(frame, id, nullptr, &error);
    } else if (result->IsPromise()) {
      result->GetValue("then")->ExecuteFunction(result, {CefV8Value::CreateFunction("promiseResolverThen", new PromiseHandler(id, true))});
      result->GetValue("catch")->ExecuteFunction(result, {CefV8Value::CreateFunction("promiseResolverCatch", new PromiseHandler(id, false))});
    } else {
      Reply(frame, id, result, nullptr);
    }
    context->Exit();
  }

  bool renderer_;
  std::map<int, Binding> bindings_;
  IMPLEMENT_REFCOUNTING(EngineApp);
};

/// Valeur de --nom=… dans les arguments (vide si absent).
std::wstring Argument(int argc, wchar_t** argv, const std::wstring& name) {
  for (int i = 1; i < argc; i++) {
    std::wstring a = argv[i];
    if (a.rfind(name + L"=", 0) == 0) return a.substr(name.size() + 1);
  }
  return L"";
}

int RunEngineProcess(HINSTANCE instance, int argc, wchar_t** argv, const std::wstring& type) {
  // Fermeture de Windows : Plume d'abord, puis ses processus, sans fenêtre d'erreur
  SetProcessShutdownParameters(type == L"crashpad-handler" ? 0x100 : 0x200, SHUTDOWN_NORETRY);
  // Plume arrêté brutalement : ses processus ne restent pas derrière lui
  auto host = Argument(argc, argv, L"--host-process-id");
  if (!host.empty()) {
    if (HANDLE parent = OpenProcess(SYNCHRONIZE, FALSE, static_cast<DWORD>(_wtoi(host.c_str())))) {
      CloseHandle(CreateThread(nullptr, 64 * 1024, [](void* p) -> DWORD {
        WaitForSingleObject(p, INFINITE);
        Sleep(1000);
        TerminateProcess(GetCurrentProcess(), 0);
        return 0;
      }, parent, STACK_SIZE_PARAM_IS_A_RESERVATION, nullptr));
    }
  }
  CefMainArgs args(instance);
  return CefExecuteProcess(args, new EngineApp(type == L"renderer"), nullptr);
}

// ───────── Fenêtre de Plume (.NET) ─────────

int Fail(const wchar_t* text) {
  MessageBoxW(nullptr, text, L"Plume", MB_OK | MB_ICONERROR);
  return 1;
}

int RunPlume(int argc, wchar_t** argv) {
  std::wstring exe(32768, L'\0');
  exe.resize(GetModuleFileNameW(nullptr, exe.data(), static_cast<DWORD>(exe.size())));
  auto folder = exe.substr(0, exe.find_last_of(L'\\'));
  // Mémoire neuve de .NET : quelques Mo entre deux nettoyages. Par défaut, elle suit le cache du processeur (plus de 25 Mo sur
  // les processeurs récents), remplie avant le premier nettoyage. Réglage lu au démarrage de .NET seulement ; Plume.dll retire
  // ensuite ces variables, pour ne pas les transmettre aux programmes qu'il ouvre.
  SetEnvironmentVariableW(L"DOTNET_GCgen0size", L"400000");
  SetEnvironmentVariableW(L"DOTNET_GCgen0MaxBudget", L"800000");
  HMODULE host = LoadLibraryExW((folder + L"\\hostfxr.dll").c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
  if (!host) return Fail(L"Un fichier de Plume manque (hostfxr.dll).\nTélécharge à nouveau Plume et remplace son dossier.");
  using Start = int(__cdecl*)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);
  auto start = reinterpret_cast<Start>(GetProcAddress(host, "hostfxr_main_startupinfo"));
  if (!start) return Fail(L"Un fichier de Plume est abîmé (hostfxr.dll).\nTélécharge à nouveau Plume et remplace son dossier.");
  auto app = folder + L"\\Plume.dll";
  int code = start(argc, const_cast<const wchar_t**>(argv), exe.c_str(), folder.c_str(), app.c_str());
  // Codes de .NET « impossible de démarrer » : sans message, Plume ne s'ouvrirait pas, sans dire pourquoi
  if ((code & 0xFFFFFF00) == 0x80008000) return Fail((L"Plume n'a pas pu démarrer (.NET, code " + std::to_wstring(static_cast<unsigned>(code)) + L").\nTélécharge à nouveau Plume et remplace son dossier.").c_str());
  return code;
}

}  // namespace

int APIENTRY wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR, int) {
  auto type = Argument(__argc, __wargv, L"--type");
  return type.empty() ? RunPlume(__argc, __wargv) : RunEngineProcess(instance, __argc, __wargv, type);
}
