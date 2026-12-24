package com.plume.browser

import android.annotation.SuppressLint
import android.app.ActivityManager
import android.app.Dialog
import android.app.DownloadManager
import android.app.PictureInPictureParams
import android.app.role.RoleManager
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.Context
import android.content.IntentFilter
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentCallbacks2
import android.content.Intent
import android.content.pm.PackageInstaller
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.net.Uri
import android.net.http.SslError
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.os.Message
import android.print.PrintAttributes
import android.print.PrintManager
import android.provider.Settings
import android.text.Editable
import android.text.InputType
import android.text.TextUtils
import android.text.TextWatcher
import android.text.format.DateUtils
import android.text.format.Formatter
import android.util.Rational
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.WindowManager
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.webkit.CookieManager
import android.webkit.RenderProcessGoneDetail
import android.webkit.ServiceWorkerClient
import android.webkit.ServiceWorkerController
import android.webkit.SslErrorHandler
import android.webkit.URLUtil
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebStorage
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.BaseAdapter
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.GridView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.addCallback
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.Lifecycle
import androidx.webkit.ProfileStore
import androidx.webkit.UserAgentMetadata
import androidx.webkit.WebSettingsCompat
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.io.File
import java.util.concurrent.Executors
import kotlin.concurrent.thread
import kotlin.math.abs

/** Barre où un glissement horizontal change d'onglet, sans gêner les boutons ni la saisie. */
@SuppressLint("ViewConstructor")
class SwipeRow(context: Context, private val enabledNow: () -> Boolean, private val onSwipe: (Int) -> Unit) : LinearLayout(context) {
    private var x0 = 0f
    private var y0 = 0f
    private val far = 56 * resources.displayMetrics.density
    override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
        if (e.actionMasked == MotionEvent.ACTION_DOWN) { x0 = e.x; y0 = e.y }
        return e.actionMasked == MotionEvent.ACTION_MOVE && enabledNow() && abs(e.x - x0) > far / 2 && abs(e.x - x0) > 2 * abs(e.y - y0)
    }
    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (e.actionMasked == MotionEvent.ACTION_UP && abs(e.x - x0) > far) onSwipe(if (e.x < x0) 1 else -1)
        return true
    }
}

class MainActivity : ComponentActivity() {
    companion object {
        /** Identifiant de la feuille de style du bloqueur, différent à chaque lancement (plus dur à repérer pour un site). */
        private val STYLE_ID = "s" + java.util.UUID.randomUUID().toString().take(8)
        private const val COLLECT = "(function(){var c=new Set(),i=new Set(),a=document.querySelectorAll('[class],[id]');for(var k=0;k<a.length;k++){var e=a[k];if(e.id)i.add(e.id);if(e.classList)for(var j=0;j<e.classList.length;j++)c.add(e.classList[j]);if(c.size+i.size>20000)break}return{c:Array.from(c),i:Array.from(i)}})()"
        private const val IDLE_MS = 15 * 60 * 1000L
        private var privateProfile: String? = null
        private var profilesCleaned = false
    }

    private lateinit var storage: Storage
    private lateinit var history: History
    private lateinit var ui: Ui
    private lateinit var address: EditText
    private lateinit var shield: TextView
    private lateinit var lock: ImageView
    private lateinit var reload: ImageView
    private lateinit var progress: ProgressBar
    private lateinit var pages: FrameLayout
    private lateinit var suggestions: LinearLayout
    private lateinit var suggestionBox: ScrollView
    private lateinit var findBar: LinearLayout
    private lateinit var topBar: View
    private lateinit var bottomBar: View
    private lateinit var btnBack: ImageView
    private lateinit var btnForward: ImageView
    private lateinit var tabCount: TextView
    private lateinit var overlay: FrameLayout

    private val tabs = mutableListOf<Tab>()
    private var current: Tab? = null
    private val closed = ArrayDeque<SavedTab>()
    private lateinit var favorites: MutableList<Favorite>
    private val handler = Handler(Looper.getMainLooper())
    private val filterThread = Executors.newSingleThreadExecutor()
    /** Sites que l'utilisateur a accepté d'ouvrir en HTTP, jusqu'à la fermeture de Plume. */
    private val httpAllowed = HashSet<String>()
    private var sheet: Dialog? = null
    private var downloadAsk: Dialog? = null

    // Lus par les fils de la WebView
    @Volatile private var adBlockOn = true
    @Volatile private var whitelist: Set<String> = emptySet()

    private var customView: View? = null
    private var customViewCallback: WebChromeClient.CustomViewCallback? = null

    private var fileCallback: ValueCallback<Array<Uri>>? = null
    private val fileChooser = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        fileCallback?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(result.resultCode, result.data))
        fileCallback = null
    }
    private val exportFile = registerForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri ->
        if (uri != null) runCatching { contentResolver.openOutputStream(uri, "wt")!!.use { it.write(storage.export().toByteArray()) } }
            .onSuccess { toast("Sauvegarde enregistrée") }.onFailure { toast("Sauvegarde impossible : ${it.message}") }
    }
    private val importFile = registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) runCatching { storage.import(contentResolver.openInputStream(uri)!!.bufferedReader().use { it.readText() }) }
            .onSuccess { toast("$it favoris ajoutés"); favorites = storage.loadFavorites(); restart() }.onFailure { toast("Fichier illisible : ${it.message}") }
    }

    private val workerClient = object : ServiceWorkerClient() {
        override fun shouldInterceptRequest(request: WebResourceRequest): WebResourceResponse? {
            val origin = request.requestHeaders.entries.firstOrNull { it.key.equals("Origin", true) || it.key.equals("Referer", true) }?.value
            val page = Privacy.hostOf(origin) ?: return null // site inconnu : dans le doute, laisser passer
            return if (adBlockOn && !isWhitelisted(page) && AdBlocker.shouldBlock(request, page)) refused() else null
        }
    }
    private val installReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) = installAnswer(intent)
    }

    // ───────────────────────── Démarrage ─────────────────────────

    override fun onCreate(savedInstanceState: Bundle?) {
        storage = Storage(this)
        val theme = findTheme(storage.theme)
        setTheme(theme.style)
        val style = if (theme.isLight) SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT) else SystemBarStyle.dark(Color.TRANSPARENT)
        enableEdgeToEdge(style, style)
        super.onCreate(null) // les onglets viennent de la session enregistrée, pas de l'état d'Android
        history = History(this)
        ui = Ui(this)
        adBlockOn = storage.adBlock
        whitelist = storage.whitelist
        favorites = storage.loadFavorites()
        AdBlocker.init(this)
        forgetPrivate()
        // Requêtes faites par le service worker d'un site : elles ne passent pas par la page
        ServiceWorkerController.getInstance().setServiceWorkerClient(workerClient)
        ContextCompat.registerReceiver(this, installReceiver, IntentFilter(Updater.ACTION), ContextCompat.RECEIVER_NOT_EXPORTED)
        buildScreen()

        onBackPressedDispatcher.addCallback(this) {
            when {
                customView != null -> exitFullscreen()
                overlay.childCount > 0 -> closeScreen()
                address.hasFocus() -> hideKeyboard()
                findBar.visibility == View.VISIBLE -> closeFind()
                current?.let(::goBack) == true -> {}
                current?.opener != null && tabs.size > 1 -> closeTab(current!!)
                else -> moveTaskToBack(true)
            }
        }

        // Écran recréé (thème, langue, appli tuée par Android) : les onglets reviennent toujours, et le lien d'origine n'est pas rouvert
        val again = savedInstanceState != null
        val start = intent.takeIf { !again && it.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0 }
        if (storage.restoreTabs || again) {
            storage.loadSession().forEach { s -> tabs.add(Tab(false).apply { pendingUrl = s.url; title = s.title }) }
            tabs.getOrNull(storage.activeTab)?.let { current = null; if (!isLink(start)) selectTab(it) }
        }
        if (!handleIntent(start) && current == null) { if (tabs.isEmpty()) newTab() else selectTab(tabs.last()) }
        thread { runCatching { history.trim() }; if (!again) runCatching { Updater.clean(applicationContext) } }
        if (storage.autoUpdateCheck && System.currentTimeMillis() - storage.lastUpdateCheck > DateUtils.DAY_IN_MILLIS) handler.postDelayed({ checkUpdate(silent = true) }, 8000)
        handler.postDelayed(idleTask, DateUtils.MINUTE_IN_MILLIS)
    }

    private fun isLink(intent: Intent?) = intent?.action == Intent.ACTION_VIEW || intent?.action == Intent.ACTION_WEB_SEARCH

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    private fun handleIntent(intent: Intent?): Boolean {
        val url = when (intent?.action) {
            Intent.ACTION_VIEW -> intent.dataString?.takeIf(Privacy::isWeb) // jamais de fichier ni de javascript:
            Intent.ACTION_WEB_SEARCH -> intent.getStringExtra("query")?.let { Privacy.toUrl(it, storage.searchUrl) }
            else -> null
        } ?: return false
        sheet?.dismiss()
        hideKeyboard()
        closeScreen()
        newTab(url)
        return true
    }

    override fun onPause() {
        super.onPause()
        saveSession()
        // Vidéo en petite fenêtre : elle continue
        if (!isInPictureInPictureMode) current?.web?.onPause()
        CookieManager.getInstance().flush()
    }

    override fun onStop() { super.onStop(); current?.web?.onPause() }
    override fun onResume() {
        super.onResume()
        current?.let { if (it.web == null) selectTab(it) else it.web?.onResume() } // page tuée par Android en arrière-plan
    }

    override fun onDestroy() {
        handler.removeCallbacksAndMessages(null)
        sheet?.dismiss()
        downloadAsk?.dismiss()
        unregisterReceiver(installReceiver)
        endPrivate()
        tabs.forEach { it.web?.destroy(); it.web = null }
        filterThread.shutdownNow()
        history.close()
        super.onDestroy()
    }

    /** Recrée l'écran. Les onglets privés n'y survivent pas : prévenir avant. */
    private fun restart(change: () -> Unit = {}) {
        val run = { change(); saveSession(); recreate() }
        if (tabs.none { it.isPrivate }) run() else sheet = ui.ask("Fermer les onglets privés ?", "Ce changement recharge Plume : tes onglets privés seront fermés.", "Continuer") { run() }
    }

    private fun saveSession() {
        val open = tabs.filter { !it.isPrivate && Privacy.isWeb(it.url) }
        storage.saveSession(open.map { SavedTab(it.url, it.title) }, open.indexOf(current))
    }

    // ───────────────────────── Écran ─────────────────────────

    private fun buildScreen() {
        val root = FrameLayout(this).apply { setBackgroundColor(ui.panel) }
        val column = ui.column()

        lock = ui.icon(R.drawable.i_search, ui.dim, 18)
        shield = ui.label("0", 12.5f, ui.dim).apply {
            setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_shield, 0, 0, 0); compoundDrawablePadding = ui.dp(3)
            gravity = Gravity.CENTER; background = ui.ripple(); isClickable = true; contentDescription = "Bloqueur de pubs"
            setPadding(ui.dp(8), 0, ui.dp(8), 0); setOnClickListener { showShield() }
        }
        address = EditText(this).apply {
            background = null; textSize = 15f; setTextColor(ui.main); setHintTextColor(ui.dim); hint = "Rechercher ou saisir une adresse"
            isSingleLine = true; imeOptions = EditorInfo.IME_ACTION_GO or EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI; importantForAutofill = View.IMPORTANT_FOR_AUTOFILL_NO
            setPadding(ui.dp(10), 0, ui.dp(4), 0); id = R.id.address
            setOnEditorActionListener { _, action, event ->
                if (action == EditorInfo.IME_ACTION_GO || event?.keyCode == KeyEvent.KEYCODE_ENTER && event.action == KeyEvent.ACTION_DOWN) { go(text.toString()); true } else false
            }
            setOnFocusChangeListener { _, focus -> addressFocus(focus) }
            addTextChangedListener(object : TextWatcher {
                override fun afterTextChanged(s: Editable) { if (hasFocus()) suggest(s.toString().trim()) }
                override fun beforeTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
                override fun onTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
            })
        }
        reload = ui.iconButton(R.drawable.i_reload, "Actualiser", 42) {
            when {
                address.hasFocus() -> address.setText("")
                (current?.progress ?: 100) < 100 -> current?.let { forget(it); it.web?.stopLoading(); updateUi() }
                current?.web?.url?.startsWith(ALERT_PAGE) == true -> current?.let { open(it, it.lastUrl) }
                else -> current?.web?.reload()
            }
        }
        val field = SwipeRow(this, { !address.hasFocus() }, ::swipeTab).apply {
            gravity = Gravity.CENTER_VERTICAL; background = ui.cut(ui.input, ui.border, 9); setPadding(ui.dp(12), 0, 0, 0)
            addView(lock)
            addView(address, LinearLayout.LayoutParams(0, MATCH_PARENT, 1f))
            addView(shield, LinearLayout.LayoutParams(WRAP_CONTENT, MATCH_PARENT))
            addView(reload)
        }
        topBar = ui.row().apply {
            setBackgroundColor(ui.panel); setPadding(ui.dp(8), ui.dp(6), ui.dp(8), ui.dp(6))
            addView(field, LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(44)))
        }
        column.addView(topBar)

        findBar = ui.row().apply { visibility = View.GONE; setBackgroundColor(ui.panel) }
        column.addView(findBar, LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(50)))

        progress = ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal).apply {
            max = 100; progressTintList = ColorStateList.valueOf(ui.accent); progressBackgroundTintList = ColorStateList.valueOf(ui.panel); visibility = View.INVISIBLE
        }
        column.addView(progress, LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(3)))

        pages = FrameLayout(this).apply { setBackgroundColor(ui.deep); isFocusableInTouchMode = true; descendantFocusability = ViewGroup.FOCUS_BEFORE_DESCENDANTS; defaultFocusHighlightEnabled = false }
        suggestions = ui.column()
        suggestionBox = ScrollView(this).apply { addView(suggestions); setBackgroundColor(ui.deep); visibility = View.GONE; isClickable = true }
        column.addView(FrameLayout(this).apply { addView(pages); addView(suggestionBox) }, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))

        btnBack = ui.iconButton(R.drawable.i_back, "Page précédente") { current?.let(::goBack) }
        btnForward = ui.iconButton(R.drawable.i_forward, "Page suivante") { current?.web?.goForward() }
        tabCount = ui.label("1", 12f, ui.main, title = true).apply { gravity = Gravity.CENTER; background = ui.cut(Color.TRANSPARENT, ui.main, 5, 2) }
        val tabsButton = FrameLayout(this).apply {
            addView(tabCount, FrameLayout.LayoutParams(ui.dp(26), ui.dp(24), Gravity.CENTER)); background = ui.ripple(); isClickable = true; contentDescription = "Onglets"; id = R.id.tabs
            setOnClickListener { showTabs() }; setOnLongClickListener { newTab(); true }
        }
        bottomBar = SwipeRow(this, { true }, ::swipeTab).apply {
            setBackgroundColor(ui.panel); gravity = Gravity.CENTER_VERTICAL
            fun put(v: View) = addView(v, LinearLayout.LayoutParams(0, ui.dp(52), 1f))
            put(btnBack); put(btnForward)
            put(ui.iconButton(R.drawable.i_home, "Accueil", tint = ui.accent) { goHome() })
            put(tabsButton)
            put(ui.iconButton(R.drawable.i_list, "Menu") { showMenu() }.apply { id = R.id.menu })
        }
        column.addView(bottomBar)

        root.addView(column)
        overlay = FrameLayout(this)
        root.addView(overlay)
        setContentView(root)
        ViewCompat.setOnApplyWindowInsetsListener(root) { v, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or WindowInsetsCompat.Type.ime())
            v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            bottomBar.visibility = if (insets.isVisible(WindowInsetsCompat.Type.ime())) View.GONE else View.VISIBLE // clavier : place à la page
            WindowInsetsCompat.CONSUMED
        }
    }

    private fun updateUi() {
        val tab = current ?: return
        if (!address.hasFocus()) address.setText(tab.url.removePrefix("https://").removeSuffix("/"))
        lock.setImageResource(if (tab.isHome) R.drawable.i_search else if (tab.isPrivate) R.drawable.i_private else if (tab.url.startsWith("https://")) R.drawable.i_lock else R.drawable.i_unlock)
        lock.imageTintList = ColorStateList.valueOf(if (!tab.isHome && !tab.url.startsWith("https://")) ui.accent else ui.dim)
        val group = tabs.count { it.isPrivate == tab.isPrivate }
        tabCount.text = if (group < 100) group.toString() else ":D"
        tabCount.setTextColor(if (tab.isPrivate) ui.accent else ui.main)
        btnBack.alpha = if (tab.web?.canGoBack() == true) 1f else 0.35f
        btnForward.alpha = if (tab.web?.canGoForward() == true) 1f else 0.35f
        updateShield()
        updateProgress()
    }

    private fun updateShield() {
        val tab = current ?: return
        shield.visibility = if (tab.isHome || address.hasFocus()) View.GONE else View.VISIBLE
        val on = adBlockOn && !isWhitelisted(tab.pageHost)
        shield.text = if (on) tab.blocked.get().toString() else "off"
        shield.alpha = if (on) 1f else 0.5f
    }

    private fun updateProgress() {
        val p = current?.progress ?: 100
        progress.progress = p
        progress.visibility = if (p in 1..99) View.VISIBLE else View.INVISIBLE
        reload.setImageResource(if (address.hasFocus() || p < 100) R.drawable.i_stop else R.drawable.i_reload)
    }

    // ───────────────────────── Barre d'adresse ─────────────────────────

    private fun addressFocus(focus: Boolean) {
        if (focus) {
            address.setText(current?.url ?: "")
            address.post { address.selectAll() }
            suggest("")
        }
        suggestionBox.visibility = if (focus) View.VISIBLE else View.GONE
        updateUi()
    }

    private fun go(text: String) {
        val t = text.trim()
        hideKeyboard()
        if (t.isNotEmpty()) open(current ?: return, Privacy.toUrl(t, storage.searchUrl))
    }

    /** Favoris et historique correspondants. Rien n'est envoyé au moteur de recherche avant la validation. */
    private fun suggest(text: String) {
        suggestions.removeAllViews()
        fun add(icon: View, title: String, url: String) = suggestions.addView(ui.item(icon, title, url.removePrefix("https://").take(80)) { hideKeyboard(); open(current!!, url) })
        if (text.isNotEmpty()) suggestions.addView(ui.item(ui.icon(R.drawable.i_search, ui.accent), text) { go(text) })
        val seen = HashSet<String>()
        favorites.filter { text.isNotEmpty() && (it.title.contains(text, true) || it.url.contains(text, true)) }.take(4)
            .forEach { if (seen.add(it.url)) add(ui.icon(R.drawable.ic_star_filled, ui.accent), it.title, it.url) }
        val visits = runCatching { history.find(text, 12) }.getOrDefault(emptyList())
        visits.forEach { if (seen.add(it.url)) add(ui.icon(R.drawable.i_history, ui.dim), it.title.ifBlank { it.url }, it.url) }
    }

    private fun hideKeyboard() {
        (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(address.windowToken, 0)
        address.clearFocus()
        current?.web?.requestFocus()
    }

    // ───────────────────────── Onglets ─────────────────────────

    private fun newTab(url: String? = null, private: Boolean = false, select: Boolean = true, nextTo: Tab? = null): Tab? {
        if (private && !WebViewFeature.isFeatureSupported(WebViewFeature.MULTI_PROFILE)) {
            toast("Mets à jour « Android System WebView » dans le Play Store pour les onglets privés")
            return null
        }
        val tab = Tab(private)
        val at = nextTo?.let { tabs.indexOf(it) + 1 } ?: tabs.size
        tabs.add(at, tab)
        tab.pendingUrl = url ?: START_PAGE
        if (select) selectTab(tab) else updateUi()
        return tab
    }

    private fun selectTab(tab: Tab) {
        val before = current
        if (before != tab) {
            before?.let { capture(it); it.lastUsed = System.currentTimeMillis(); it.web?.onPause() }
            closeFind()
            current = tab
            clearPages()
            secure(tab.isPrivate)
        }
        tab.lastUsed = System.currentTimeMillis()
        val web = ensureWeb(tab)
        if (web.parent == null) pages.addView(web, FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT))
        if (!address.hasFocus()) web.requestFocus()
        web.onResume()
        tab.pendingUrl?.let { tab.pendingUrl = null; open(tab, it) }
        freeTabs()
        updateUi()
    }

    /** Contenu privé à l'écran : ni capture, ni aperçu dans les applis récentes. */
    private fun secure(on: Boolean) = if (on) window.addFlags(WindowManager.LayoutParams.FLAG_SECURE) else window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)

    /** Retire la page affichée. Le focus reste ici : sinon Android le donne à la barre d'adresse. */
    private fun clearPages() {
        exitFullscreen()
        if (!address.hasFocus()) pages.requestFocus()
        pages.removeAllViews()
    }

    private fun swipeTab(direction: Int) {
        val group = tabs.filter { it.isPrivate == current?.isPrivate }
        group.getOrNull(group.indexOf(current) + direction)?.let(::selectTab)
    }

    private fun closeTab(tab: Tab) = closeTabs(listOf(tab))

    private fun closeTabs(list: List<Tab>) {
        val shown = current
        val index = tabs.indexOf(shown)
        val gone = list.filter { it in tabs }
        if (gone.isEmpty()) return
        val left = shown != null && shown in gone
        if (left) { current = null; clearPages() }
        tabs.removeAll(gone)
        for (tab in gone) if (!tab.isPrivate && Privacy.isWeb(tab.url)) { closed.addLast(SavedTab(tab.url, tab.title)); if (closed.size > 20) closed.removeFirst() }
        if (gone.any { it.isPrivate } && tabs.none { it.isPrivate }) { gone.firstOrNull { it.isPrivate && it.web != null }?.web?.clearCache(true); endPrivate() }
        gone.forEach { it.web?.destroy(); it.web = null; it.navigation++; forget(it) }
        if (!left) return updateUi()
        // Retour à l'onglet qui avait ouvert celui-ci, sinon au plus proche du même genre
        val same = tabs.filter { it.isPrivate == shown!!.isPrivate }
        val next = shown!!.opener?.takeIf { it in tabs } ?: (if (same.isEmpty()) tabs else same).minByOrNull { abs(tabs.indexOf(it) - index) }
        if (next != null) selectTab(next) else newTab()
    }

    private fun reopenClosed() { closed.removeLastOrNull()?.let { newTab(it.url) } ?: toast("Aucun onglet fermé") }

    /** Page précédente, sans repasser par un avertissement ni par la page qui l'a causé (elle le rouvrirait sans fin). */
    private fun goBack(tab: Tab): Boolean {
        val web = tab.web ?: return false
        val list = web.copyBackForwardList()
        fun same(a: String, b: String) = a.substringAfter("://").trimEnd('/') == b.substringAfter("://").trimEnd('/')
        val at = list.currentIndex
        val bad = tab.lastUrl.takeIf { web.url?.startsWith(ALERT_PAGE) == true }
        var i = at - 1
        while (i >= 0 && list.getItemAtIndex(i).url.let { it.startsWith(ALERT_PAGE) || bad != null && same(it, bad) }) i--
        if (i < 0) return if (bad != null) { open(tab, START_PAGE); true } else false
        forget(tab)
        web.goBackOrForward(i - at)
        return true
    }

    /** Navigation abandonnée ou remplacée : plus rien n'est attendu. */
    private fun forget(tab: Tab) { tab.requested = null; tab.upgradedFrom = null; tab.badCertificate = null }

    private fun goHome() { hideKeyboard(); closeScreen(); current?.let { open(it, START_PAGE) } }

    /** Ouvre une adresse : liens nettoyés, HTTPS d'abord. */
    private fun open(tab: Tab, url: String) {
        val web = tab.web ?: run { tab.pendingUrl = url; return }
        forget(tab)
        if (!Privacy.isWeb(url)) { web.loadUrl(if (url == START_PAGE) startUrl(tab) else url); return }
        tab.upgrades = 0
        web.loadUrl(prepare(tab, url, clean = true))
    }

    private fun prepare(tab: Tab, source: String, clean: Boolean): String {
        val url = if (clean && storage.cleanLinks) Privacy.stripTracking(source) ?: source else source
        val secure = if (storage.httpsOnly && Privacy.hostOf(url) !in httpAllowed) Privacy.toHttps(url) else null
        tab.upgradedFrom = if (secure != null) url else null
        tab.requested = secure ?: url
        val attempt = ++tab.attempt
        // Port HTTPS qui ne répond pas : inutile d'attendre la minute du moteur
        if (secure != null) handler.postDelayed({ if (tab.attempt == attempt && tab.requested == secure) alert(tab, "http", url, "delai") }, 15_000)
        return secure ?: url
    }

    /** Page d'avertissement : « http » (pas de HTTPS), « certificat », ou « erreur » (site injoignable). */
    private fun alert(tab: Tab, kind: String, url: String, reason: String = "") {
        forget(tab)
        // Une page jamais ouverte n'a rien à faire dans l'historique
        if (!tab.isPrivate && kind != "erreur") runCatching { history.remove(url); Privacy.toHttps(url)?.let(history::remove) }
        tab.web?.let { it.stopLoading(); it.loadUrl("$ALERT_PAGE?k=$kind&u=${Uri.encode(url)}&r=${Uri.encode(reason)}&${colors()}") }
        tab.lastUrl = url
    }

    private fun colors(): String = ui.theme.let { t ->
        "a=${Uri.encode(t.accent)}&bg=${Uri.encode(t.bgDeep)}&in=${Uri.encode(t.bgInput)}&bd=${Uri.encode(t.border)}&tx=${Uri.encode(t.textMain)}&dm=${Uri.encode(t.textDim)}&l=${if (t.isLight) 1 else 0}"
    }

    private fun startUrl(tab: Tab) = "$START_PAGE?${colors()}&s=${Uri.encode(storage.searchUrl)}&w=${storage.wallpaper}&p=${if (tab.isPrivate) 1 else 0}"

    /** Tuiles de la page d'accueil : les favoris. */
    private fun fillStart(web: WebView) {
        if (web.url?.startsWith(START_PAGE) != true) return
        val arr = JSONArray()
        favorites.forEach { f ->
            val icon = f.iconPath.takeIf { it.isNotEmpty() }?.let { runCatching { BitmapFactory.decodeFile(it)?.toDataUrl() }.getOrNull() } ?: ""
            arr.put(JSONObject().put("t", f.title).put("u", f.url).put("i", icon))
        }
        web.evaluateJavascript("plumeTiles($arr)", null)
    }

    // ───────────────────────── Vue web d'un onglet ─────────────────────────

    @SuppressLint("SetJavaScriptEnabled")
    private fun ensureWeb(tab: Tab): WebView {
        tab.web?.let { return it }
        val web = WebView(this)
        if (tab.isPrivate) WebViewCompat.setProfile(web, privateProfile ?: "prive-${System.currentTimeMillis()}".also { name ->
            privateProfile = name
            runCatching { ProfileStore.getInstance().getOrCreateProfile(name).serviceWorkerController.setServiceWorkerClient(workerClient) }
        })
        web.setBackgroundColor(ui.deep)
        web.importantForAutofill = View.IMPORTANT_FOR_AUTOFILL_YES // Proton Pass et les autres gestionnaires de mots de passe
        web.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            loadWithOverviewMode = true
            useWideViewPort = true
            builtInZoomControls = true
            displayZoomControls = false
            setSupportZoom(true)
            setSupportMultipleWindows(true)
            javaScriptCanOpenWindowsAutomatically = false
            mediaPlaybackRequiresUserGesture = true
            allowFileAccess = false
            allowContentAccess = false
            mixedContentMode = WebSettings.MIXED_CONTENT_COMPATIBILITY_MODE
            textZoom = storage.textZoom
        }
        applyIdentity(web, tab.desktop)
        applyDark(web)
        tab.web = web
        applyScripts(tab)
        web.webViewClient = PageClient(tab)
        web.webChromeClient = PageChrome(tab)
        web.setDownloadListener { url, agent, disposition, mime, size -> askDownload(tab, url, agent, disposition, mime, size) }
        web.setOnLongClickListener { longPress(tab, web) }
        tab.saved?.let { web.restoreState(it); tab.saved = null }
        return web
    }

    /** Un navigateur ordinaire, pas une page dans une appli : sinon certains sites (connexion Google…) refusent de s'ouvrir. */
    private fun applyIdentity(web: WebView, desktop: Boolean) {
        val normal = WebSettings.getDefaultUserAgent(this).replace("; wv", "").replace(Regex(" Version/\\d+\\.\\d+"), "").replace(Regex("; Build/[^;)]+"), "").replace(Regex(" Build/[^;)]+"), "")
        web.settings.userAgentString = if (desktop) normal.replaceFirst(Regex("\\([^)]*\\)"), "(X11; Linux x86_64)").replace(" Mobile", "") else normal
        if (WebViewFeature.isFeatureSupported(WebViewFeature.USER_AGENT_METADATA)) runCatching {
            val data = WebSettingsCompat.getUserAgentMetadata(web.settings)
            WebSettingsCompat.setUserAgentMetadata(web.settings, UserAgentMetadata.Builder(data)
                .setBrandVersionList(data.brandVersionList.filter { it.brand != "Android WebView" }).setMobile(!desktop)
                .setPlatform(if (desktop) "Linux" else "Android").build())
        }
    }

    /** Fond sous les pages : blanc comme partout ailleurs (un site sans fond écrit en noir), sombre pour Plume et les sites assombris. */
    private fun paintBackground(web: WebView, url: String?) = web.setBackgroundColor(if (Privacy.isWeb(url ?: "") && !storage.forceDark) Color.WHITE else ui.deep)

    private fun applyDark(web: WebView) {
        // Les sites qui ont un thème sombre l'affichent toujours ; cette option assombrit en plus ceux qui n'en ont pas.
        // C'est le moteur qui s'en charge, sans script : bien plus léger que l'outil utilisé sur ordinateur.
        if (WebViewFeature.isFeatureSupported(WebViewFeature.ALGORITHMIC_DARKENING)) WebSettingsCompat.setAlgorithmicDarkeningAllowed(web.settings, storage.forceDark)
    }

    private val youtubeScript by lazy { runCatching { assets.open("youtube-adblock.js").bufferedReader().use { it.readText() } }.getOrDefault("") }

    /** Scripts lancés avant ceux des pages : refus du pistage, pubs YouTube. */
    private fun applyScripts(tab: Tab) {
        val web = tab.web ?: return
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) return
        tab.scripts.forEach { runCatching { it.remove() } }
        tab.scripts.clear()
        val all = setOf("*")
        tab.scripts.add(WebViewCompat.addDocumentStartJavaScript(web, Privacy.GPC_SCRIPT, all))
        if (adBlockOn && youtubeScript.isNotEmpty()) {
            val config = JSONObject().put("enabled", true).put("whitelist", JSONArray(whitelist.toList()))
            tab.scripts.add(WebViewCompat.addDocumentStartJavaScript(web, youtubeScript.replace("/*PLUME_CONFIG*/{}", config.toString()), all))
        }
    }

    // ───────────────────────── Mémoire ─────────────────────────

    private val idleTask = object : Runnable {
        override fun run() { freeTabs(); handler.postDelayed(this, DateUtils.MINUTE_IN_MILLIS) }
    }

    /** Pages gardées prêtes en arrière-plan, selon la mémoire du téléphone. */
    private val keepAlive by lazy {
        val info = ActivityManager.MemoryInfo().also { (getSystemService(ACTIVITY_SERVICE) as ActivityManager).getMemoryInfo(it) }
        when { info.totalMem > 7L shl 30 -> 6; info.totalMem > 3L shl 30 -> 3; else -> 1 }
    }

    /** Décharge les onglets les moins récents : leur page est rechargée au retour, avec son historique. */
    private fun freeTabs(keep: Int = keepAlive) {
        val now = System.currentTimeMillis()
        tabs.filter { it != current && it.web != null }.sortedByDescending { it.lastUsed }
            .forEachIndexed { i, tab -> if (i >= keep || now - tab.lastUsed > IDLE_MS) unload(tab) }
    }

    private fun unload(tab: Tab) {
        val web = tab.web ?: return
        val state = Bundle()
        if (web.saveState(state) != null) tab.saved = state else tab.pendingUrl = tab.lastUrl.ifEmpty { START_PAGE }
        tab.requested?.let { tab.pendingUrl = it } // page pas encore arrivée : redemandée au retour
        tab.web = null
        tab.scripts.clear()
        web.destroy()
    }

    override fun onTrimMemory(level: Int) {
        super.onTrimMemory(level)
        if (level >= ComponentCallbacks2.TRIM_MEMORY_BACKGROUND) freeTabs(0)
        else if (level != ComponentCallbacks2.TRIM_MEMORY_UI_HIDDEN) freeTabs(1)
    }

    private fun capture(tab: Tab) {
        val web = tab.web ?: return
        if (web.width == 0 || web.height == 0) return
        runCatching {
            val scale = 360f / web.width
            val bitmap = Bitmap.createBitmap(360, (minOf(web.height, web.width * 5 / 4) * scale).toInt().coerceAtLeast(1), Bitmap.Config.RGB_565)
            Canvas(bitmap).apply { scale(scale, scale); translate(-web.scrollX.toFloat(), -web.scrollY.toFloat()); web.draw(this) }
            tab.thumb = bitmap
        }
    }

    // ───────────────────────── Navigation privée ─────────────────────────

    /** Au démarrage : supprime les profils privés des lancements précédents. */
    private fun forgetPrivate() {
        if (profilesCleaned || !WebViewFeature.isFeatureSupported(WebViewFeature.MULTI_PROFILE)) return
        profilesCleaned = true
        runCatching { ProfileStore.getInstance().let { store -> store.allProfileNames.filter { it.startsWith("prive-") }.forEach { runCatching { store.deleteProfile(it) } } } }
    }

    /** Dernier onglet privé fermé : cookies et données effacés tout de suite, le profil lui-même au prochain démarrage. */
    private fun endPrivate() {
        val name = privateProfile ?: return
        privateProfile = null
        runCatching { ProfileStore.getInstance().getProfile(name)?.let { it.cookieManager.removeAllCookies(null); it.webStorage.deleteAllData(); it.geolocationPermissions.clearAll() } }
    }

    private fun cookies(tab: Tab): CookieManager =
        if (tab.isPrivate) privateProfile?.let { ProfileStore.getInstance().getProfile(it)?.cookieManager } ?: CookieManager.getInstance() else CookieManager.getInstance()

    // ───────────────────────── Comportement des pages ─────────────────────────

    private inner class PageClient(private val tab: Tab) : WebViewClient() {

        /** Chaque ressource (image, script, cadre…), sur un fil de la WebView. */
        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
            if (!adBlockOn || request.isForMainFrame || request.url.scheme?.startsWith("http") != true || isWhitelisted(tab.pageHost)) return null
            if (!AdBlocker.shouldBlock(request, tab.pageHost)) return null
            tab.blocked.incrementAndGet()
            handler.post { if (tab == current) updateShield() }
            return refused()
        }

        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            val uri = request.url
            val url = uri.toString()
            return when (uri.scheme?.lowercase()) {
                "http", "https" -> {
                    if (!request.isForMainFrame) return false
                    if (blockedPopup(url)) return true
                    if (!request.isRedirect) tab.upgrades = 0
                    // Le site renvoie lui-même de HTTPS vers HTTP : insister tournerait en rond
                    val tried = tab.upgradedFrom
                    val downgraded = request.isRedirect && storage.httpsOnly && Privacy.toHttps(url) != null && Privacy.hostOf(url) !in httpAllowed
                    if (downgraded && (tried != null && Privacy.hostOf(url) == Privacy.hostOf(tried) || ++tab.upgrades > 4)) {
                        handler.post { alert(tab, "http", url) }
                        return true
                    }
                    val better = prepare(tab, url, clean = !request.isRedirect)
                    if (better == url) false else { view.loadUrl(better); true }
                }
                "about" -> false
                // Seulement un lien d'une page de Plume : jamais la redirection d'un site ouvert depuis elle
                "plume" -> { if (request.isForMainFrame && !request.isRedirect && view.url?.startsWith(INTERNAL) == true) command(tab, uri); true }
                "file" -> !url.startsWith(INTERNAL) || view.url?.startsWith(INTERNAL) != true
                "intent" -> { forget(tab); if (request.hasGesture()) openApp(tab, url); true } // seulement après un vrai toucher
                "data", "javascript", "vbscript", "content", "blob" -> true // jamais en page principale
                else -> { // mailto:, tel:, market:…
                    if (request.isForMainFrame) forget(tab)
                    if (request.hasGesture()) runCatching { startActivity(Intent(Intent.ACTION_VIEW, uri).addCategory(Intent.CATEGORY_BROWSABLE)) }
                    true
                }
            }
        }

        /** Onglet ouvert par une page vers une régie publicitaire : refermé aussitôt. */
        private fun blockedPopup(url: String): Boolean {
            val opener = tab.openerHost ?: return false
            val host = Privacy.hostOf(url) ?: return false
            tab.openerHost = null
            if (!adBlockOn || isWhitelisted(opener) || !AdBlocker.shouldBlockPopup(url, host, opener)) return false
            handler.post { closeTab(tab); toast("Pop-up publicitaire bloquée") }
            return true
        }

        override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
            if (Privacy.isWeb(url) && blockedPopup(url)) return
            tab.navigation++
            tab.requested = null
            tab.pageHost = Privacy.hostOf(url)
            tab.blocked.set(0)
            tab.favicon = favicon
            tab.title = ""
            if (Privacy.isWeb(url)) tab.lastUrl = url else if (url.startsWith(START_PAGE)) tab.lastUrl = ""
            paintBackground(view, url)
            if (tab == current) updateUi()
        }

        override fun onPageCommitVisible(view: WebView, url: String) {
            if (url.startsWith("https://")) tab.upgradedFrom = null
            cosmetic(tab)
        }

        override fun onPageFinished(view: WebView, url: String) {
            if (url.startsWith(START_PAGE)) { view.clearFocus(); fillStart(view) }
            val navigation = tab.navigation
            cosmetic(tab)
            // Pubs ajoutées après coup
            for (delay in longArrayOf(2000, 6000)) handler.postDelayed({ if (tab.navigation == navigation) cosmetic(tab) }, delay)
            if (tab == current) updateUi()
        }

        override fun doUpdateVisitedHistory(view: WebView, url: String, isReload: Boolean) {
            if (Privacy.isWeb(url)) {
                tab.lastUrl = url
                if (!tab.isPrivate && !isReload) runCatching { history.add(url, tab.title) }
            }
            if (tab == current) updateUi()
        }

        override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
            if (!request.isForMainFrame) return
            val url = request.url.toString()
            val from = tab.upgradedFrom
            if (tab.badCertificate != null && tab.badCertificate == Privacy.hostOf(url)) return handler.post { alert(tab, if (from != null) "http" else "certificat", from ?: url) }.let {}
            if (from != null && Privacy.hostOf(url) == Privacy.hostOf(from) && error.errorCode != ERROR_HOST_LOOKUP) return handler.post { alert(tab, "http", from) }.let {}
            if (!Privacy.isWeb(url) || error.errorCode == ERROR_UNKNOWN || error.errorCode == 0) return // chargement interrompu, téléchargement…
            val reason = when (error.errorCode) {
                ERROR_HOST_LOOKUP -> "adresse"
                ERROR_CONNECT, ERROR_IO -> "connexion"
                ERROR_TIMEOUT -> "delai"
                ERROR_FAILED_SSL_HANDSHAKE -> "securite"
                ERROR_REDIRECT_LOOP -> "boucle"
                else -> ""
            }
            handler.post { alert(tab, "erreur", url, reason) }
        }

        @SuppressLint("WebViewClientOnReceivedSslError")
        override fun onReceivedSslError(view: WebView, sslHandler: SslErrorHandler, error: SslError) {
            sslHandler.cancel() // jamais de passage en force : le certificat ne prouve pas que c'est le bon site
            val from = tab.upgradedFrom
            val host = Privacy.hostOf(error.url)
            // Une image ou un pisteur au certificat périmé ne remplace pas la page
            if (host == Privacy.hostOf(tab.requested)) handler.post { if (from != null) alert(tab, "http", from) else alert(tab, "certificat", error.url) }
            else if (host != tab.pageHost) tab.badCertificate = host // retour en arrière : onReceivedError suit
        }

        /** La page a planté (ou Android a repris sa mémoire) : rechargée, au lieu de fermer Plume. */
        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            if (tab.web != view) return true
            (view.parent as? ViewGroup)?.removeView(view)
            tab.web = null
            tab.scripts.clear()
            tab.saved = null
            tab.pendingUrl = tab.url.ifEmpty { START_PAGE }
            view.destroy()
            if (tab == current) {
                exitFullscreen()
                if (!lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) return true // rouverte au retour dans Plume
                val now = System.currentTimeMillis()
                if (detail.didCrash()) tab.crashes.addLast(now)
                while (tab.crashes.isNotEmpty() && tab.crashes.first() < now - DateUtils.MINUTE_IN_MILLIS) tab.crashes.removeFirst()
                if (tab.crashes.size > 3) { tab.pendingUrl = START_PAGE; toast("Cette page plante à répétition") }
                handler.post { if (tab == current) selectTab(tab) }
            }
            return true
        }
    }

    private fun openApp(tab: Tab, url: String) {
        runCatching {
            val intent = Intent.parseUri(url, Intent.URI_INTENT_SCHEME).apply { addCategory(Intent.CATEGORY_BROWSABLE); component = null; selector = null }
            val web = intent.dataString?.takeIf(Privacy::isWeb)
            // Lien web sans appli précise : reste dans cet onglet (un onglet privé ne doit pas ressortir en onglet normal)
            if (web != null && (intent.`package` == null || intent.`package` == packageName)) return open(tab, web)
            try { startActivity(intent) } catch (e: ActivityNotFoundException) {
                intent.getStringExtra("browser_fallback_url")?.takeIf(Privacy::isWeb)?.let { open(tab, it) }
            }
        }
    }

    /** Boutons des pages internes de Plume. */
    private fun command(tab: Tab, uri: Uri) {
        when (uri.host) {
            "ajouter" -> editFavorite(null)
            "modifier" -> favorites.getOrNull(uri.getQueryParameter("i")?.toIntOrNull() ?: -1)?.let(::favoriteMenu)
            "http" -> uri.getQueryParameter("u")?.takeIf(Privacy::isWeb)?.let { url -> Privacy.hostOf(url)?.let(httpAllowed::add); open(tab, url) }
            "retour" -> if (!goBack(tab)) open(tab, START_PAGE)
        }
    }

    /** Masque les emplacements de pub : la page donne ses classes, Plume ne renvoie que les règles utiles. */
    private fun cosmetic(tab: Tab) {
        val web = tab.web ?: return
        val host = tab.pageHost ?: return
        if (!adBlockOn || isWhitelisted(host)) return
        val navigation = tab.navigation
        web.evaluateJavascript(COLLECT) { raw ->
            if (raw == null || raw == "null" || tab.navigation != navigation || filterThread.isShutdown) return@evaluateJavascript
            filterThread.execute {
                val css = runCatching {
                    val o = JSONObject(raw)
                    fun list(key: String) = o.getJSONArray(key).let { a -> List(a.length()) { a.optString(it) }.filter { it.length in 1..99 } }
                    AdBlocker.cosmeticCss(host, list("c"), list("i"))
                }.getOrNull() ?: return@execute
                if (css.isEmpty()) return@execute
                handler.post {
                    if (tab.navigation == navigation) tab.web?.evaluateJavascript(
                        "(function(){var s=document.getElementById('$STYLE_ID');if(!s){s=document.createElement('style');s.id='$STYLE_ID';(document.head||document.documentElement).appendChild(s)}var t=${JSONObject.quote(css)};if(s.textContent!==t)s.textContent=t})()", null)
                }
            }
        }
    }

    private inner class PageChrome(private val tab: Tab) : WebChromeClient() {
        override fun onProgressChanged(view: WebView, value: Int) { tab.progress = value; if (tab == current) updateProgress() }

        override fun onReceivedTitle(view: WebView, title: String?) {
            if (view.url?.startsWith(ALERT_PAGE) == true) { tab.title = ""; return }
            tab.title = title?.takeIf { !it.startsWith("file://") } ?: ""
            if (!tab.isPrivate && Privacy.isWeb(tab.lastUrl) && tab.title.isNotBlank()) runCatching { history.title(tab.lastUrl, tab.title) }
        }

        override fun onReceivedIcon(view: WebView, icon: Bitmap?) {
            tab.favicon = icon
            // Favori ajouté avant d'avoir son icône
            val i = favorites.indexOfFirst { it.iconPath.isEmpty() && Privacy.hostOf(it.url) == tab.pageHost }
            if (i >= 0 && icon != null && !tab.isPrivate) { favorites[i] = favorites[i].copy(iconPath = storage.saveIcon(favorites[i].url, icon)); storage.saveFavorites(favorites) }
        }

        override fun onCreateWindow(view: WebView, isDialog: Boolean, isUserGesture: Boolean, resultMsg: Message): Boolean {
            if (!isUserGesture) return false // pop-up que personne n'a demandée
            val child = Tab(tab.isPrivate).apply { openerHost = tab.pageHost; opener = tab }
            tabs.add(tabs.indexOf(tab) + 1, child)
            val web = ensureWeb(child)
            selectTab(child)
            (resultMsg.obj as WebView.WebViewTransport).webView = web
            resultMsg.sendToTarget()
            return true
        }

        override fun onCloseWindow(window: WebView) { tabs.firstOrNull { it.web == window }?.let(::closeTab) }
        override fun onShowCustomView(view: View, callback: CustomViewCallback) = enterFullscreen(view, callback)
        override fun onHideCustomView() = exitFullscreen()

        override fun onShowFileChooser(webView: WebView, callback: ValueCallback<Array<Uri>>, params: FileChooserParams): Boolean {
            fileCallback?.onReceiveValue(null)
            fileCallback = callback
            return try { fileChooser.launch(params.createIntent()); true } catch (e: ActivityNotFoundException) { fileCallback = null; false }
        }
    }

    private fun refused() = WebResourceResponse("text/plain", "utf-8", 403, "Bloque", emptyMap(), ByteArrayInputStream(ByteArray(0)))

    private fun isWhitelisted(host: String?) = !host.isNullOrEmpty() && whitelist.any { hostMatches(host, it) }

    // ───────────────────────── Vidéo plein écran et petite fenêtre ─────────────────────────

    private fun enterFullscreen(view: View, callback: WebChromeClient.CustomViewCallback) {
        if (customView != null) { callback.onCustomViewHidden(); return }
        customView = view
        customViewCallback = callback
        view.setBackgroundColor(Color.BLACK)
        view.keepScreenOn = true
        (window.decorView as FrameLayout).addView(view, FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT))
        WindowCompat.getInsetsController(window, window.decorView).apply {
            hide(WindowInsetsCompat.Type.systemBars()); systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    private fun exitFullscreen() {
        val view = customView ?: return
        (window.decorView as FrameLayout).removeView(view)
        WindowCompat.getInsetsController(window, window.decorView).show(WindowInsetsCompat.Type.systemBars())
        customViewCallback?.onCustomViewHidden()
        customView = null
        customViewCallback = null
    }

    /** Bouton d'accueil pendant une vidéo en plein écran : elle continue dans une petite fenêtre, comme Video Popout. */
    override fun onUserLeaveHint() {
        super.onUserLeaveHint()
        if (customView != null) runCatching { enterPictureInPictureMode(PictureInPictureParams.Builder().setAspectRatio(Rational(16, 9)).build()) }
    }

    // ───────────────────────── Téléchargements ─────────────────────────

    private fun askDownload(tab: Tab, url: String, agent: String, disposition: String?, mime: String?, size: Long) {
        if (!Privacy.isWeb(url)) return toast("Ce type de téléchargement n'est pas pris en charge")
        forget(tab)
        updateUi()
        if (tab.opener != null && tab.lastUrl.isEmpty()) handler.post { closeTab(tab) } // onglet ouvert juste pour ce fichier
        if (downloadAsk?.isShowing == true) return // une page ne peut pas empiler les demandes
        val name = URLUtil.guessFileName(url, disposition, mime)
        downloadAsk = ui.ask("Télécharger ?", name + if (size > 0) "\n" + Formatter.formatShortFileSize(this, size) else "", "Télécharger") { download(tab, url, agent, name, mime) }
    }

    private fun download(tab: Tab, url: String, agent: String, name: String, mime: String?) {
        try {
            val request = DownloadManager.Request(Uri.parse(url)).apply {
                if (mime != null) setMimeType(mime)
                cookies(tab).getCookie(url)?.let { addRequestHeader("Cookie", it) }
                addRequestHeader("User-Agent", agent)
                setTitle(name)
                setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, name)
                else setDestinationInExternalFilesDir(this@MainActivity, Environment.DIRECTORY_DOWNLOADS, name)
            }
            (getSystemService(DOWNLOAD_SERVICE) as DownloadManager).enqueue(request)
            toast("Téléchargement : $name")
        } catch (e: Exception) { toast("Téléchargement impossible : ${e.message}") }
    }

    // ───────────────────────── Menus ─────────────────────────

    private fun longPress(tab: Tab, web: WebView): Boolean {
        val hit = web.hitTestResult
        val image = hit.type == WebView.HitTestResult.IMAGE_TYPE || hit.type == WebView.HitTestResult.SRC_IMAGE_ANCHOR_TYPE
        if (!image && hit.type != WebView.HitTestResult.SRC_ANCHOR_TYPE) return false
        web.requestFocusNodeHref(Handler(Looper.getMainLooper()) { m ->
            val link = m.data.getString("url")?.takeIf(Privacy::isWeb)
            val src = (m.data.getString("src") ?: hit.extra).takeIf { image && it != null && Privacy.isWeb(it) }
            if (link != null || src != null) sheet = ui.sheet(null) { close ->
                addView(ui.label((link ?: src)!!, 13f, ui.dim).apply { setPadding(ui.dp(18), ui.dp(16), ui.dp(18), ui.dp(8)); maxLines = 3; ellipsize = TextUtils.TruncateAt.END })
                fun act(icon: Int, text: String, run: () -> Unit) = addView(ui.item(ui.icon(icon), text) { close(); run() })
                if (link != null) {
                    act(R.drawable.i_plus, "Ouvrir dans un nouvel onglet") { newTab(link, tab.isPrivate, select = false, nextTo = tab); toast("Onglet ouvert") }
                    act(R.drawable.i_private, "Ouvrir dans un onglet privé") { newTab(link, private = true) }
                    act(R.drawable.i_check, "Copier le lien") { copy(Privacy.stripTracking(link) ?: link) }
                    act(R.drawable.i_share, "Partager le lien") { share(link, "") }
                }
                if (src != null) {
                    act(R.drawable.i_image, "Ouvrir l'image") { newTab(src, tab.isPrivate, nextTo = tab) }
                    act(R.drawable.i_download, "Télécharger l'image") { download(tab, src, web.settings.userAgentString, URLUtil.guessFileName(src, null, null), null) }
                }
            }
            true
        }.obtainMessage())
        return true
    }

    private fun showMenu() {
        val tab = current ?: return
        val page = !tab.isHome
        sheet = ui.sheet(null) { close ->
            // Actions rapides sur la page
            addView(ui.row().apply {
                setPadding(ui.dp(8), ui.dp(10), ui.dp(8), 0)
                fun quick(icon: Int, text: String, on: Boolean, tint: Int = ui.main, run: () -> Unit) = addView(ui.column().apply {
                    gravity = Gravity.CENTER; background = ui.ripple(); alpha = if (on) 1f else 0.35f; setPadding(0, ui.dp(10), 0, ui.dp(8))
                    addView(ui.icon(icon, tint)); addView(ui.label(text, 11.5f, ui.dim).apply { gravity = Gravity.CENTER; setPadding(0, ui.dp(5), 0, 0) })
                    if (on) { isClickable = true; setOnClickListener { close(); run() } }
                }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
                val fav = favorites.any { it.url == tab.url }
                quick(if (fav) R.drawable.ic_star_filled else R.drawable.ic_star, if (fav) "Favori" else "Ajouter", page, if (fav) ui.accent else ui.main) { toggleFavorite(tab) }
                quick(R.drawable.i_share, "Partager", page) { share(tab.url, tab.title) }
                quick(R.drawable.i_search, "Rechercher", page) { openFind() }
                quick(R.drawable.i_desktop, "Ordinateur", page, if (tab.desktop) ui.accent else ui.main) { toggleDesktop(tab) }
                quick(R.drawable.i_moon, "Assombrir", true, if (storage.forceDark) ui.accent else ui.main) { setDark(!storage.forceDark) }
            })
            addView(ui.line())
            fun act(icon: Int, text: String, run: () -> Unit) = addView(ui.item(ui.icon(icon), text) { close(); run() })
            act(R.drawable.i_plus, "Nouvel onglet") { newTab() }
            act(R.drawable.i_private, "Nouvel onglet privé") { newTab(private = true) }
            if (closed.isNotEmpty()) act(R.drawable.i_undo, "Rouvrir l'onglet fermé") { reopenClosed() }
            act(R.drawable.ic_star, "Favoris") { showFavorites() }
            act(R.drawable.i_history, "Historique") { showHistory() }
            act(R.drawable.i_download, "Téléchargements") { runCatching { startActivity(Intent(DownloadManager.ACTION_VIEW_DOWNLOADS)) } }
            if (page) act(R.drawable.i_save, "Imprimer ou enregistrer en PDF") {
                tab.web?.let { (getSystemService(PRINT_SERVICE) as PrintManager).print(tab.name, it.createPrintDocumentAdapter(tab.name), PrintAttributes.Builder().build()) }
            }
            act(R.drawable.i_trash, "GX Cleaner") { showCleaner() }
            act(R.drawable.i_settings, "Paramètres") { showSettings() }
        }
    }

    private fun toggleDesktop(tab: Tab) {
        tab.desktop = !tab.desktop
        tab.web?.let { applyIdentity(it, tab.desktop); it.reload() }
    }

    private fun setDark(on: Boolean) {
        storage.forceDark = on
        tabs.forEach { t -> t.web?.let { applyDark(it); paintBackground(it, it.url) } }
        current?.web?.reload()
        toast(if (on) "Tous les sites sont assombris" else "Couleurs d'origine des sites")
    }

    private fun showShield() {
        val tab = current ?: return
        val host = tab.pageHost?.removePrefix("www.") ?: return
        sheet = ui.sheet("Bloqueur de pubs") { close ->
            val off = isWhitelisted(tab.pageHost)
            addView(ui.label(when {
                !adBlockOn -> "Le bloqueur est désactivé dans les paramètres."
                off -> "Désactivé sur $host."
                else -> "${tab.blocked.get().let { if (it > 1) "$it pubs et pisteurs bloqués" else if (it == 1) "1 pub ou pisteur bloqué" else "Rien à bloquer" }} sur cette page.\n${AdBlocker.count} filtres actifs."
            }, 15f, ui.dim).apply { setPadding(ui.dp(18), 0, ui.dp(18), ui.dp(8)) })
            if (adBlockOn) addView(ui.toggle("Bloquer sur $host", null, !off) { on ->
                val set = storage.whitelist.toMutableSet()
                if (on) set.removeAll { hostMatches(host, it) || hostMatches("www.$host", it) } else set.add(host)
                setWhitelist(set)
                close()
                tab.web?.reload()
            })
        }
    }

    private fun setWhitelist(set: Set<String>) { storage.whitelist = set; whitelist = set; tabs.forEach(::applyScripts) }

    // ───────────────────────── Recherche dans la page ─────────────────────────

    private fun openFind() {
        val web = current?.web ?: return
        findBar.removeAllViews()
        val count = ui.label("", 13f, ui.dim)
        val field = EditText(this).apply {
            background = null; hint = "Rechercher dans la page"; textSize = 15f; setTextColor(ui.main); setHintTextColor(ui.dim); isSingleLine = true
            setPadding(ui.dp(16), 0, ui.dp(8), 0)
            addTextChangedListener(object : TextWatcher {
                override fun afterTextChanged(s: Editable) { web.findAllAsync(s.toString()); if (s.isEmpty()) count.text = "" }
                override fun beforeTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
                override fun onTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
            })
        }
        web.setFindListener { index, total, done -> if (done) count.text = if (total == 0) "0" else "${index + 1}/$total" }
        findBar.addView(field, LinearLayout.LayoutParams(0, MATCH_PARENT, 1f))
        findBar.addView(count)
        findBar.addView(ui.iconButton(R.drawable.i_up, "Précédent", 44) { web.findNext(false) })
        findBar.addView(ui.iconButton(R.drawable.i_down, "Suivant", 44) { web.findNext(true) })
        findBar.addView(ui.iconButton(R.drawable.i_stop, "Fermer", 44) { closeFind() })
        findBar.visibility = View.VISIBLE
        field.requestFocus()
        field.postDelayed({ (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).showSoftInput(field, 0) }, 120)
    }

    private fun closeFind() {
        if (findBar.visibility != View.VISIBLE) return
        current?.web?.let { it.clearMatches(); it.setFindListener(null) }
        (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(findBar.windowToken, 0)
        findBar.visibility = View.GONE
    }

    // ───────────────────────── Écrans ─────────────────────────

    private fun closeScreen() { overlay.removeAllViews(); pages.visibility = View.VISIBLE; secure(current?.isPrivate == true) }
    private fun showScreen(title: String, content: View, actions: List<View> = emptyList()) {
        hideKeyboard()
        overlay.removeAllViews()
        pages.visibility = View.INVISIBLE // la page cachée ne dessine plus, et son menu de sélection disparaît
        overlay.addView(ui.screen(title, content, actions) { closeScreen() })
    }

    private fun showTabs(private: Boolean = current?.isPrivate == true) {
        if (overlay.childCount == 0) current?.let(::capture)
        val shown = tabs.filter { it.isPrivate == private }.toMutableList()
        val grid = GridView(this).apply {
            columnWidth = ui.dp(160); numColumns = GridView.AUTO_FIT; stretchMode = GridView.STRETCH_COLUMN_WIDTH
            horizontalSpacing = ui.dp(10); verticalSpacing = ui.dp(10); setPadding(ui.dp(10), ui.dp(10), ui.dp(10), ui.dp(10)); clipToPadding = false
            selector = android.graphics.drawable.ColorDrawable(Color.TRANSPARENT)
        }
        grid.adapter = object : BaseAdapter() {
            override fun getCount() = shown.size
            override fun getItem(i: Int) = shown[i]
            override fun getItemId(i: Int) = i.toLong()
            override fun getView(i: Int, old: View?, parent: ViewGroup): View {
                val tab = shown[i]
                val active = tab == current
                return ui.column().apply {
                    background = ui.cut(ui.panel, if (active) ui.accent else ui.border, 14, if (active) 2 else 1); setPadding(ui.dp(2), ui.dp(2), ui.dp(2), ui.dp(2))
                    addView(ui.row().apply {
                        setPadding(ui.dp(8), 0, 0, 0)
                        addView(ui.siteIcon(tab.favicon, tab.url, 18))
                        addView(ui.label(tab.name, 13f).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END; setPadding(ui.dp(8), 0, 0, 0) }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
                        addView(ui.iconButton(R.drawable.i_stop, "Fermer ${tab.name}", 38, ui.dim) { shown.remove(tab); closeTab(tab); if (shown.isEmpty()) showTabs(current?.isPrivate == true) else showTabs(private) })
                    }, LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(40)))
                    addView(ImageView(context).apply {
                        setBackgroundColor(ui.deep)
                        val thumb = tab.thumb
                        if (thumb != null) {
                            // Haut de la page, sur toute la largeur
                            setImageBitmap(thumb); scaleType = ImageView.ScaleType.MATRIX
                            addOnLayoutChangeListener { _, l, _, r, _, _, _, _, _ -> imageMatrix = Matrix().apply { val k = (r - l) / thumb.width.toFloat(); setScale(k, k) } }
                        } else { setImageResource(R.drawable.ic_launcher_monochrome); alpha = 0.25f }
                    }, LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(150)).apply { bottomMargin = ui.dp(14) })
                    setOnClickListener { closeScreen(); selectTab(tab) }
                }
            }
        }
        val content = ui.column()
        content.addView(ui.row().apply {
            setBackgroundColor(ui.panel)
            for (p in listOf(false, true)) addView(ui.label(if (p) "Privés (${tabs.count { it.isPrivate }})" else "Onglets (${tabs.count { !it.isPrivate }})", 14f, if (p == private) ui.accent else ui.dim, title = true).apply {
                gravity = Gravity.CENTER; background = ui.ripple(); isClickable = true; setOnClickListener { showTabs(p) }
            }, LinearLayout.LayoutParams(0, ui.dp(44), 1f))
        })
        if (shown.isEmpty()) content.addView(ui.label(if (private) "Aucun onglet privé.\nHistorique, cookies et cache sont effacés à la fermeture du dernier." else "Aucun onglet.", 15f, ui.dim).apply { gravity = Gravity.CENTER; setPadding(ui.dp(32), 0, ui.dp(32), 0) }, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        else content.addView(grid, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        content.addView(ui.row().apply {
            setBackgroundColor(ui.panel); setPadding(ui.dp(12), ui.dp(8), ui.dp(12), ui.dp(8))
            addView(ui.button("Tout fermer", false) {
                sheet = ui.ask(if (private) "Fermer les onglets privés ?" else "Fermer tous les onglets ?", "${shown.size} onglets seront fermés.", "Fermer") { closeScreen(); closeTabs(shown.toList()) }
            }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginEnd = ui.dp(10) })
            addView(ui.button(if (private) "Onglet privé" else "Nouvel onglet") { closeScreen(); newTab(private = private) }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
        })
        showScreen("Onglets", content)
        secure(private || current?.isPrivate == true)
        grid.setSelection(shown.indexOf(current).coerceAtLeast(0))
    }

    private fun showFavorites() {
        val list = ui.column()
        if (favorites.isEmpty()) list.addView(ui.label("Aucun favori. Ouvre un site, puis Menu → Ajouter.", 15f, ui.dim).apply { setPadding(ui.dp(18), ui.dp(24), ui.dp(18), 0) })
        favorites.forEach { fav ->
            val icon = fav.iconPath.takeIf { it.isNotEmpty() }?.let { BitmapFactory.decodeFile(it) }
            list.addView(ui.item(ui.siteIcon(icon, fav.url), fav.title, fav.url.removePrefix("https://"), ui.iconButton(R.drawable.ic_more, "Options", 42) { favoriteMenu(fav) }) { closeScreen(); open(current!!, fav.url) })
        }
        showScreen("Favoris", ScrollView(this).apply { addView(list) }, listOf(ui.iconButton(R.drawable.i_plus, "Ajouter") { editFavorite(null) }))
    }

    private fun favoritesChanged() {
        storage.saveFavorites(favorites)
        current?.web?.let(::fillStart)
        if (overlay.childCount > 0) showFavorites()
        updateUi()
    }

    private fun toggleFavorite(tab: Tab) {
        val old = favorites.firstOrNull { it.url == tab.url }
        if (old != null) removeFavorite(old) else { favorites.add(Favorite(tab.name, tab.url, storage.saveIcon(tab.url, tab.favicon))); favoritesChanged(); toast("Ajouté aux favoris") }
    }

    private fun removeFavorite(fav: Favorite) {
        favorites.remove(fav)
        if (fav.iconPath.isNotEmpty()) File(fav.iconPath).delete()
        favoritesChanged()
        toast("Favori retiré")
    }

    private fun moveFavorite(fav: Favorite, by: Int) {
        val i = favorites.indexOfFirst { it.url == fav.url }
        if (i < 0 || i + by !in favorites.indices) return
        favorites.add(i + by, favorites.removeAt(i))
        favoritesChanged()
    }

    private fun favoriteMenu(fav: Favorite) {
        sheet = ui.sheet(fav.title) { close ->
            fun act(icon: Int, text: String, run: () -> Unit) = addView(ui.item(ui.icon(icon), text) { close(); run() })
            act(R.drawable.i_plus, "Ouvrir dans un nouvel onglet") { closeScreen(); newTab(fav.url) }
            act(R.drawable.i_text, "Modifier") { editFavorite(fav) }
            val i = favorites.indexOfFirst { it.url == fav.url }
            if (i > 0) act(R.drawable.i_up, "Déplacer avant") { moveFavorite(fav, -1) }
            if (i in 0 until favorites.size - 1) act(R.drawable.i_down, "Déplacer après") { moveFavorite(fav, 1) }
            act(R.drawable.i_trash, "Supprimer") { removeFavorite(fav) }
        }
    }

    private fun editFavorite(fav: Favorite?) {
        fun field(hint: String, value: String, uri: Boolean) = EditText(this).apply {
            this.hint = hint; setText(value); textSize = 15f; setTextColor(ui.main); setHintTextColor(ui.dim); background = ui.cut(ui.input, ui.border, 8); isSingleLine = true
            setPadding(ui.dp(12), ui.dp(12), ui.dp(12), ui.dp(12)); if (uri) inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
        }
        val name = field("Nom", fav?.title ?: "", false)
        val link = field("Adresse", fav?.url ?: "", true)
        sheet = ui.sheet(if (fav == null) "Ajouter un raccourci" else "Modifier le favori") { close ->
            for (f in listOf(name, link)) addView(f, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { setMargins(ui.dp(18), 0, ui.dp(18), ui.dp(10)) })
            addView(ui.button("Enregistrer") {
                val url = Privacy.toUrl(link.text.toString().trim(), "")
                if (Privacy.hostOf(url) == null) return@button toast("Adresse invalide")
                val title = name.text.toString().trim().ifEmpty { Privacy.hostOf(url)!!.removePrefix("www.") }
                if (fav == null) favorites.add(Favorite(title, url)) else favorites.indexOf(fav).takeIf { it >= 0 }?.let { favorites[it] = fav.copy(title = title, url = url) }
                close(); favoritesChanged()
            }, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { setMargins(ui.dp(18), ui.dp(4), ui.dp(18), ui.dp(8)) })
        }
    }

    private fun showHistory() {
        val list = ListView(this).apply { divider = null }
        var visits = history.find("", 500)
        val adapter = object : BaseAdapter() {
            override fun getCount() = visits.size
            override fun getItem(i: Int) = visits[i]
            override fun getItemId(i: Int) = i.toLong()
            override fun getView(i: Int, old: View?, parent: ViewGroup): View {
                val v = visits[i]
                val day = DateUtils.getRelativeTimeSpanString(v.time, System.currentTimeMillis(), DateUtils.MINUTE_IN_MILLIS)
                return ui.item(ui.siteIcon(null, v.url, 26), v.title.ifBlank { v.url }, "$day · ${v.url.removePrefix("https://")}",
                    ui.iconButton(R.drawable.i_stop, "Retirer", 42, ui.dim) { history.remove(v.url); visits = visits - v; notifyDataSetChanged() }) { closeScreen(); open(current!!, v.url) }
            }
        }
        list.adapter = adapter
        val search = EditText(this).apply {
            hint = "Rechercher dans l'historique"; textSize = 15f; setTextColor(ui.main); setHintTextColor(ui.dim); background = ui.cut(ui.input, ui.border, 8); isSingleLine = true; setPadding(ui.dp(12), ui.dp(10), ui.dp(12), ui.dp(10))
            addTextChangedListener(object : TextWatcher {
                override fun afterTextChanged(s: Editable) { visits = history.find(s.toString().trim(), 500); adapter.notifyDataSetChanged() }
                override fun beforeTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
                override fun onTextChanged(s: CharSequence, a: Int, b: Int, c: Int) {}
            })
        }
        showScreen("Historique", ui.column().apply {
            addView(search, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { setMargins(ui.dp(12), ui.dp(10), ui.dp(12), ui.dp(6)) })
            addView(list, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        }, listOf(ui.iconButton(R.drawable.i_trash, "Tout effacer") { sheet = ui.ask("Effacer l'historique ?", "Toutes les pages visitées seront oubliées.", "Effacer") { history.clear(); showHistory() } }))
    }

    private fun showCleaner() {
        val names = listOf("Historique", "Cookies (déconnecte des sites)", "Fichiers en cache", "Données des sites", "Onglets ouverts")
        sheet = ui.sheet("GX Cleaner") { close ->
            val boxes = names.mapIndexed { i, name -> CheckBox(this@MainActivity).apply { text = name; textSize = 15f; setTextColor(ui.main); isChecked = i == 0 || i == 2; setPadding(ui.dp(10), ui.dp(12), 0, ui.dp(12)) } }
            boxes.forEach { addView(it, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { setMargins(ui.dp(14), 0, ui.dp(14), 0) }) }
            addView(ui.button("Nettoyer") {
                close()
                if (boxes[4].isChecked) closeTabs(tabs.toList()) // d'abord : une page encore ouverte recréerait cookies et historique
                if (boxes[0].isChecked) { history.clear(); closed.clear() }
                if (boxes[1].isChecked) CookieManager.getInstance().removeAllCookies(null)
                if (boxes[2].isChecked) (tabs.firstOrNull { !it.isPrivate && it.web != null }?.web ?: WebView(this@MainActivity)).clearCache(true)
                if (boxes[3].isChecked) WebStorage.getInstance().deleteAllData()
                toast("Nettoyage terminé")
            }, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { setMargins(ui.dp(18), ui.dp(8), ui.dp(18), ui.dp(8)) })
        }
    }

    // ───────────────────────── Paramètres ─────────────────────────

    private fun showSettings() {
        val list = ui.column()
        fun choice(title: String, value: String, run: () -> Unit) = list.addView(ui.item(null, title, value, ui.icon(R.drawable.i_forward, ui.dim, 18)) { run() })
        fun toggle(title: String, sub: String?, value: Boolean, set: (Boolean) -> Unit) = list.addView(ui.toggle(title, sub, value, set))

        list.addView(ui.section("Apparence"))
        choice("Thème", ui.theme.name) {
            sheet = ui.choose("Thème", THEMES.map { it.name }, THEMES.indexOf(ui.theme), THEMES.map { Color.parseColor(it.accent) }) { val key = THEMES[it].key; restart { storage.theme = key } }
        }
        choice("Fond de l'accueil", WALLPAPERS.firstOrNull { it.first == storage.wallpaper }?.second ?: "") {
            sheet = ui.choose("Fond de l'accueil", WALLPAPERS.map { it.second }, WALLPAPERS.indexOfFirst { it.first == storage.wallpaper }) {
                storage.wallpaper = WALLPAPERS[it].first; tabs.forEach { t -> if (t.isHome && t.web != null) open(t, START_PAGE) }; showSettings()
            }
        }
        toggle("Assombrir tous les sites", "Les sites qui ont un thème sombre l'utilisent déjà.", storage.forceDark) { setDark(it) }
        val zooms = listOf(80, 90, 100, 110, 125, 150, 175)
        choice("Taille du texte des sites", "${storage.textZoom} %") {
            sheet = ui.choose("Taille du texte", zooms.map { "$it %" }, zooms.indexOf(storage.textZoom)) { storage.textZoom = zooms[it]; tabs.forEach { t -> t.web?.settings?.textZoom = zooms[it] }; showSettings() }
        }

        list.addView(ui.section("Navigation"))
        choice("Moteur de recherche", SEARCH_ENGINES.entries.firstOrNull { it.value == storage.searchUrl }?.key ?: "") {
            sheet = ui.choose("Moteur de recherche", SEARCH_ENGINES.keys.toList(), SEARCH_ENGINES.values.indexOf(storage.searchUrl)) { storage.searchUrl = SEARCH_ENGINES.values.elementAt(it); showSettings() }
        }
        toggle("Rouvrir les onglets au démarrage", null, storage.restoreTabs) { storage.restoreTabs = it }
        if (Build.VERSION.SDK_INT >= 29) choice("Navigateur par défaut", "Ouvrir les liens des autres applis dans Plume") {
            val role = getSystemService(RoleManager::class.java)
            if (role.isRoleHeld(RoleManager.ROLE_BROWSER)) toast("Plume est déjà le navigateur par défaut") else roleRequest.launch(role.createRequestRoleIntent(RoleManager.ROLE_BROWSER))
        }

        list.addView(ui.section("Protection"))
        toggle("Bloqueur de pubs", "${AdBlocker.count} filtres : EasyList, EasyPrivacy, Liste FR. Pubs YouTube comprises.", adBlockOn) { on ->
            storage.adBlock = on; adBlockOn = on; tabs.forEach(::applyScripts); current?.web?.reload(); updateUi()
        }
        choice("Sites sans bloqueur", if (whitelist.isEmpty()) "Aucun" else whitelist.sorted().joinToString(", ")) {
            if (whitelist.isEmpty()) return@choice toast("Touche le bouclier d'un site pour l'ajouter")
            val sites = whitelist.sorted()
            sheet = ui.choose("Toucher un site pour y remettre le bloqueur", sites, -1) { setWhitelist(whitelist - sites[it]); showSettings() }
        }
        choice("Mettre les filtres à jour", "Fait tout seul chaque semaine") {
            toast("Mise à jour des filtres…")
            thread { val n = AdBlocker.update(applicationContext, force = true); handler.post { toast("$n listes mises à jour"); if (overlay.childCount > 0) showSettings() } }
        }
        toggle("HTTPS automatique", "Prévient quand un site n'a pas de connexion sécurisée.", storage.httpsOnly) { storage.httpsOnly = it }
        toggle("Nettoyer les liens", "Retire les paramètres de pistage (fbclid, utm_…).", storage.cleanLinks) { storage.cleanLinks = it }
        choice("GX Cleaner", "Historique, cookies, cache") { showCleaner() }

        list.addView(ui.section("Sauvegarde"))
        choice("Exporter", "Favoris et réglages dans un fichier") { exportFile.launch("plume-sauvegarde.json") }
        choice("Importer", "Reprendre une sauvegarde") { importFile.launch(arrayOf("application/json", "application/octet-stream", "text/plain")) }

        list.addView(ui.section("Plume"))
        choice("Mettre à jour", "Version ${Updater.currentVersion(this)}") { checkUpdate(silent = false) }
        toggle("Chercher les mises à jour chaque jour", null, storage.autoUpdateCheck) { storage.autoUpdateCheck = it }
        list.addView(View(this), LinearLayout.LayoutParams(1, ui.dp(24)))
        val old = (overlay.getChildAt(0) as? ViewGroup)?.getChildAt(1) as? ScrollView
        val y = old?.takeIf { it.tag == "reglages" }?.scrollY ?: 0
        val scroll = ScrollView(this).apply { addView(list); tag = "reglages" }
        showScreen("Paramètres", scroll)
        scroll.post { scroll.scrollTo(0, y) }
    }

    private val roleRequest = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { }

    // ───────────────────────── Mise à jour ─────────────────────────

    private var waitingUpdate: Update? = null
    private val installPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        val update = waitingUpdate
        waitingUpdate = null
        if (update != null) if (packageManager.canRequestPackageInstalls()) getUpdate(update) else toast("Sans cet accord, Plume ne peut pas se mettre à jour")
    }

    private fun checkUpdate(silent: Boolean) {
        if (!silent) toast("Recherche d'une mise à jour…")
        thread {
            val result = runCatching { Updater.check(applicationContext) }
            handler.post {
                if (isDestroyed) return@post
                storage.lastUpdateCheck = System.currentTimeMillis()
                val update = result.getOrNull()
                when {
                    update != null -> sheet = ui.ask("Plume ${update.version} est disponible", "Version actuelle : ${Updater.currentVersion(this)}. ${Formatter.formatShortFileSize(this, update.size)} à télécharger.", "Mettre à jour") { getUpdate(update) }
                    silent -> {}
                    result.isFailure -> toast("Vérification impossible : ${result.exceptionOrNull()?.message}")
                    else -> toast("Plume est à jour")
                }
            }
        }
    }

    private fun getUpdate(update: Update) {
        if (!packageManager.canRequestPackageInstalls()) {
            // Demandé une seule fois par Android ; la mise à jour continue toute seule au retour
            sheet = ui.ask("Autoriser les mises à jour", "Android demande ton accord pour que Plume s'installe lui-même. Active « Autoriser cette source », puis reviens en arrière.", "Ouvrir le réglage") {
                waitingUpdate = update
                runCatching { installPermission.launch(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName"))) }
            }
            return
        }
        val state = ui.label("0 %", 15f, ui.dim).apply { setPadding(ui.dp(18), 0, ui.dp(18), ui.dp(20)) }
        val dialog = ui.sheet("Téléchargement de Plume ${update.version}") { addView(state) }
        sheet = dialog
        thread {
            val result = runCatching { Updater.download(applicationContext, update) { p -> handler.post { state.text = "$p %" } } }
            handler.post {
                if (isDestroyed) return@post
                dialog.dismiss()
                val apk = result.getOrElse { return@post toast("Mise à jour impossible : ${it.message}") }
                if (Updater.sameSignature(this, apk)) thread { runCatching { Updater.install(applicationContext, apk) }.onFailure { e -> handler.post { toast("Installation impossible : ${e.message}") } } }
                else sheet = ui.ask("Signature différente", "Cette version n'est pas signée avec la même clé que celle installée : Android refuse de l'installer par-dessus. Exporte d'abord tes favoris, désinstalle Plume, puis installe la nouvelle version depuis GitHub et importe ta sauvegarde.", "Exporter") { exportFile.launch("plume-sauvegarde.json") }
            }
        }
    }

    /** Réponse d'Android pendant l'installation. */
    private fun installAnswer(intent: Intent) {
        when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, -100)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                @Suppress("DEPRECATION") val ask = intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)
                if (ask != null) runCatching { startActivity(ask) }
            }
            PackageInstaller.STATUS_SUCCESS, PackageInstaller.STATUS_FAILURE_ABORTED, -100 -> {}
            else -> toast("Installation refusée : ${intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE)}")
        }
    }

    // ───────────────────────── Divers ─────────────────────────

    private fun share(url: String, title: String) = startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).apply {
        type = "text/plain"; putExtra(Intent.EXTRA_TEXT, Privacy.stripTracking(url) ?: url); putExtra(Intent.EXTRA_SUBJECT, title)
    }, "Partager"))

    private fun copy(text: String) {
        (getSystemService(CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("Lien", text))
        if (Build.VERSION.SDK_INT < 33) toast("Lien copié")
    }

    private fun toast(text: String) = Toast.makeText(this, text, Toast.LENGTH_SHORT).show()

    // ───────────────────────── Banc de test ─────────────────────────

    internal val testTabs: List<Tab> get() = tabs
    internal val testCurrent: Tab? get() = current
    internal fun testOpen(url: String) = open(current!!, url)
    internal fun testNew(url: String?, private: Boolean = false) = newTab(url, private)
    internal fun testUnload(tab: Tab) = unload(tab)
    internal fun testSelect(tab: Tab) = selectTab(tab)
    internal fun testShow(what: String) { when (what) { "menu" -> showMenu(); "onglets" -> showTabs(); "parametres" -> showSettings(); "historique" -> showHistory(); "favoris" -> showFavorites(); "nettoyage" -> showCleaner(); "bouclier" -> showShield(); "recherche" -> openFind() } }
    internal fun testCloseAll() { sheet?.dismiss(); downloadAsk?.dismiss(); closeScreen() }
    internal fun testFavorite(title: String, url: String) { favorites.add(Favorite(title, url)); favoritesChanged() }
    internal fun testDark(on: Boolean) = setDark(on)
}
