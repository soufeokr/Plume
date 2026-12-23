package com.plume.browser

import android.graphics.Bitmap
import android.util.Base64
import android.util.Log
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.webkit.WebViewCompat
import org.junit.Test
import org.junit.runner.RunWith
import java.io.ByteArrayOutputStream
import java.net.ServerSocket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/** Banc de test sur émulateur : Plume sur de vraies pages, avec captures d'écran (relevées dans le journal par le workflow). */
@RunWith(AndroidJUnit4::class)
class PlumeTest {
    private val ins = InstrumentationRegistry.getInstrumentation()
    private lateinit var scene: ActivityScenario<MainActivity>
    private val failures = ArrayList<String>()

    private fun say(text: String) { Log.i("BANC", text) }
    private fun expect(ok: Boolean, name: String, detail: String = "") { say("${if (ok) "OK" else "ECHEC"} $name $detail"); if (!ok) failures.add("$name $detail") }
    private fun <T> ui(run: (MainActivity) -> T): T { var r: T? = null; scene.onActivity { r = run(it) }; @Suppress("UNCHECKED_CAST") return r as T }
    private fun until(ms: Long, test: () -> Boolean): Boolean { val end = System.currentTimeMillis() + ms; while (System.currentTimeMillis() < end) { if (test()) return true; Thread.sleep(150) }; return false }
    private fun js(code: String): String {
        val done = CountDownLatch(1); var out = ""
        ui { a -> a.testCurrent!!.web!!.evaluateJavascript(code) { out = it ?: ""; done.countDown() } }
        done.await(10, TimeUnit.SECONDS); return out
    }
    private fun shot(name: String) {
        ins.waitForIdleSync(); Thread.sleep(900)
        val full = ins.uiAutomation.takeScreenshot() ?: return say("pas de capture $name")
        val small = Bitmap.createScaledBitmap(full, 420, full.height * 420 / full.width, true)
        val data = Base64.encodeToString(ByteArrayOutputStream().also { small.compress(Bitmap.CompressFormat.JPEG, 72, it) }.toByteArray(), Base64.NO_WRAP)
        data.chunked(3000).forEachIndexed { i, part -> Log.i("CAPTURE", "$name $i $part"); if (i % 20 == 19) Thread.sleep(50) }
    }
    private fun open(url: String, wait: Long = 25_000): Boolean {
        ui { it.testOpen(url) }
        Thread.sleep(700)
        return until(wait) { ui { it.testCurrent!!.progress == 100 && it.testCurrent!!.web?.progress == 100 } }
    }

    /** Petit serveur local, en HTTP : page simple, page à pubs, page claire, vidéo absente. */
    private val server = ServerSocket(0)
    private val asked = java.util.Collections.synchronizedList(ArrayList<String>())
    private fun serve() = thread(isDaemon = true) {
        while (true) {
            val s = runCatching { server.accept() }.getOrNull() ?: break
            thread(isDaemon = true) {
                runCatching {
                    val reader = s.getInputStream().bufferedReader()
                    val path = reader.readLine().split(' ')[1]
                    asked.add(path)
                    while (reader.readLine().isNotEmpty()) { }
                    if (path == "/lente") Thread.sleep(5000)
                    val head = when (path) {
                        "/vers-plume" -> "302 Found\r\nLocation: plume://http?u=http://neverssl.com/"
                        "/p" -> "302 Found\r\nLocation: /p?utm_source=x"
                        "/fichier.zip" -> "200 OK\r\nContent-Type: application/zip\r\nContent-Disposition: attachment; filename=\"fichier.zip\""
                        else -> "200 OK\r\nContent-Type: text/html; charset=utf-8"
                    }
                    val body = when {
                        path == "/image" -> "<title>Page /image</title><h1>Image</h1><img src='https://expired.badssl.com/x.png' onerror='window.image=\"refusee\"'>"
                        path == "/ouvre" -> "<title>Page /ouvre</title><div onclick=\"window.open('/pop')\" style='position:fixed;top:0;left:0;right:0;bottom:0;background:#cde'>Toucher ici</div>"
                        path.startsWith("/pub") -> "<title>Pubs</title><body style='background:#fff'><h1>Page à pubs</h1><div id=a class='ads-banner' style='height:80px;background:red'>PUB</div><script src='/banner/adsense/x.js?ad_box_'></script>" +
                            "<script>window.gpc=navigator.globalPrivacyControl;var r=document.createElement('script');r.onload=function(){window.regie='chargee'};r.onerror=function(){window.regie='bloquee'};r.src='https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js';document.head.append(r)</script>"
                        path.startsWith("/claire") -> "<title>Claire</title><body style='background:#fff;color:#111'><h1>Page claire</h1>" + "<p>Texte de la page, assez long pour remplir la ligne.</p>".repeat(30)
                        path.startsWith("/cookie") -> "<title>Cookie</title><script>document.cookie='secret=1;max-age=9999';localStorage.x=1</script>cookie"
                        else -> "<title>Page $path</title><h1>$path</h1><a href='/suite' style='display:block;font-size:90px;padding:60px'>Lien vers la suite</a>"
                    }.toByteArray()
                    s.getOutputStream().apply { write("HTTP/1.1 $head\r\nContent-Length: ${body.size}\r\nConnection: close\r\n\r\n".toByteArray()); write(body); flush() }
                    s.close()
                }
            }
        }
    }

    private fun webUrl(): String = ui { it.testCurrent!!.web?.url ?: "" }
    /** La page affichée est bien celle-ci, chargée. */
    private fun shown(url: String, wait: Long = 10_000) = until(wait) { webUrl() == url && js("document.title").contains("Page " + url.substringAfter("://").substringAfter('/').let { "/$it" }) }
    /** Page interne réellement affichée (web.url donne déjà l'adresse en attente). */
    private fun inside(page: String, wait: Long = 15_000) = until(wait) { js("location.href").contains(page) && js("document.readyState") == "\"complete\"" }
    private fun back() { ui { a -> a.onBackPressedDispatcher.onBackPressed() }; Thread.sleep(500) }
    /** Nouvel onglet, affiché et chargé. */
    private fun fresh(url: String): Tab { val tab = ui { it.testNew(url)!! }; expect(shown(url), "onglet neuf", url); return tab }
    /** Adresse injoignable : attend la page d'avertissement. */
    private fun warn(url: String, name: String) {
        ui { it.testOpen(url) }
        expect(inside("alerte.html") && webUrl().startsWith(ALERT_PAGE), name, webUrl().take(80))
        Thread.sleep(800)
    }

    /** Retours, avertissements, redirections, téléchargement, onglets ouverts par une page. */
    private fun navigation(base: String) {
        // Port libre puis refermé : le port 1 est interdit par Chromium, l'erreur ne serait pas « connexion refusée »
        val closed = "http://127.0.0.1:${ServerSocket(0).use { it.localPort }}/"

        // Retour depuis un avertissement
        fresh("$base/a"); warn(closed, "avertissement injoignable")
        back(); expect(shown("$base/a"), "retour d'un avertissement", webUrl())
        fresh("$base/a"); open("$base/b"); expect(shown("$base/b"), "page B", webUrl()); warn(closed, "avertissement après B")
        back(); expect(shown("$base/b"), "retour vers B", webUrl())
        back(); expect(shown("$base/a"), "retour vers A", webUrl())

        // Image au certificat expiré
        fresh("$base/image")
        expect(until(15_000) { js("window.image") == "\"refusee\"" }, "image au certificat expiré refusée", js("window.image")); Thread.sleep(4000)
        expect(webUrl() == "$base/image", "page gardée malgré l'image", webUrl())

        // Un site ne commande pas Plume par une redirection
        ui { it.testNew(null) }
        expect(inside("start.html"), "accueil avant redirection", webUrl().take(80))
        js("(function(){var a=document.createElement('a');a.href='$base/vers-plume';document.body.append(a);a.click()})()")
        expect(until(8000) { "/vers-plume" in asked }, "lien vers la redirection suivi")
        expect(!until(6000) { ui { it.testCurrent!!.url }.contains("neverssl") || webUrl().contains("neverssl") }, "redirection plume:// ignorée", webUrl().take(80))

        // Redirection qui ajoute un paramètre de pistage
        ui { it.testNew("$base/p") }
        expect(shown("$base/p?utm_source=x", 15_000), "redirection avec pistage chargée", webUrl()); Thread.sleep(1500)
        val turns = synchronized(asked) { asked.count { it == "/p" || it.startsWith("/p?") } }
        expect(turns in 1..5, "pas de boucle de redirection", "$turns demandes")

        // Téléchargement : la page reste
        fresh("$base/a"); ui { it.testOpen("$base/fichier.zip") }
        expect(until(8000) { "/fichier.zip" in asked }, "téléchargement demandé"); Thread.sleep(3000); shot("telechargement")
        ui { it.testCloseAll() }; Thread.sleep(9000)
        expect(shown("$base/a", 1000), "page gardée après téléchargement", webUrl())

        // Onglet ouvert par un vrai toucher, puis retour
        val a = fresh("$base/ouvre"); fresh("$base/b"); fresh("$base/c")
        ui { it.testSelect(a) }; expect(shown("$base/ouvre"), "onglet A réaffiché", webUrl()); Thread.sleep(1500)
        val at = IntArray(2)
        val (width, height) = ui { a.web!!.getLocationOnScreen(at); a.web!!.width to a.web!!.height }
        ins.uiAutomation.executeShellCommand("input tap ${at[0] + width / 2} ${at[1] + height / 2}").close()
        expect(until(10_000) { ui { it.testCurrent !== a } } && shown("$base/pop"), "onglet ouvert par un toucher", webUrl())
        back(); expect(until(5000) { ui { it.testCurrent === a } } && shown("$base/ouvre"), "retour à l'onglet d'origine", webUrl())

        // Page lente : son adresse est connue tout de suite
        val early = ui { it.testNew("$base/lente")!!.url }
        expect(early.contains("/lente"), "adresse d'une page lente", early)
        expect(shown("$base/lente", 15_000), "page lente chargée", webUrl())

        // Changer d'onglet ne donne pas le focus à la barre d'adresse
        fresh("$base/a"); ui { it.testSelect(a) }; Thread.sleep(1000)
        expect(ui { m -> m.testCurrent === a && !m.findViewById<android.widget.EditText>(R.id.address).hasFocus() }, "barre d'adresse sans focus")
    }

    @Test fun tout() {
        serve()
        val base = "http://127.0.0.1:${server.localPort}"
        scene = ActivityScenario.launch(MainActivity::class.java)
        say("WebView ${WebViewCompat.getCurrentWebViewPackage(ins.targetContext)?.versionName}")

        // Accueil
        ui { a -> listOf("YouTube" to "https://m.youtube.com/", "Wikipédia" to "https://fr.wikipedia.org/", "GitHub" to "https://github.com/", "Anime-sama" to "https://anime-sama.fr/").forEach { a.testFavorite(it.first, it.second) } }
        until(10_000) { ui { it.testCurrent!!.progress == 100 } }
        expect(until(8000) { js("document.querySelectorAll('.tile').length") == "5" }, "tuiles de l'accueil", js("document.querySelectorAll('.tile').length"))
        shot("accueil")

        // Bloqueur
        expect(until(60_000) { AdBlocker.count > 50_000 }, "listes de filtres", "${AdBlocker.count}")
        open("http://localtest.me:${server.localPort}/pub") // EasyList ne masque rien sur 127.0.0.1
        expect(until(8000) { js("window.regie") == "\"bloquee\"" }, "régie bloquée", js("window.regie"))
        expect(until(8000) { js("getComputedStyle(document.getElementById('a')).display") == "\"none\"" }, "emplacement masqué", js("getComputedStyle(document.getElementById('a')).display"))
        expect(js("window.gpc") == "true", "refus du pistage", js("window.gpc"))
        expect(ui { it.testCurrent!!.blocked.get() } > 0, "compteur du bouclier")
        shot("pubs"); ui { it.testShow("bouclier") }; shot("bouclier"); ui { it.testCloseAll() }

        // Mode sombre forcé
        open("$base/claire"); ui { it.testDark(true) }; Thread.sleep(2500); shot("sombre")
        ui { it.testDark(false) }; Thread.sleep(1000)

        // Liens nettoyés
        open("$base/lien?id=1&utm_source=x&fbclid=y")
        expect(asked.any { it == "/lien?id=1" } && asked.none { it.contains("fbclid") }, "lien nettoyé")

        // HTTPS automatique
        open("http://example.com/"); Thread.sleep(1500)
        expect(ui { it.testCurrent!!.url }.startsWith("https://example.com"), "HTTPS automatique", ui { it.testCurrent!!.url })
        open("http://neverssl.com/")
        val warned = until(25_000) { ui { it.testCurrent!!.web!!.url ?: "" }.startsWith(ALERT_PAGE) }
        expect(warned, "avertissement HTTP", ui { it.testCurrent!!.web!!.url ?: "" }.take(80)); shot("alerte-http")
        open("https://expired.badssl.com/")
        expect(until(15_000) { js("document.title").contains("identité") }, "certificat refusé"); shot("alerte-certificat")

        // Onglets : déchargement et retour
        val first = ui { it.testNew("$base/un")!! }; until(10_000) { ui { first.progress == 100 } }; Thread.sleep(600)
        open("$base/deux")
        ui { it.testNew("$base/trois") }; Thread.sleep(2000)
        ui { it.testUnload(first) }; expect(ui { first.web == null }, "onglet déchargé")
        ui { it.testSelect(first) }
        expect(until(10_000) { js("document.title").contains("/deux") }, "onglet revenu", js("document.title"))
        expect(ui { first.web!!.canGoBack() }, "historique de l'onglet gardé")

        // Onglet privé
        if (androidx.webkit.WebViewFeature.isFeatureSupported(androidx.webkit.WebViewFeature.MULTI_PROFILE)) {
            open("$base/cookie"); expect(js("document.cookie").contains("secret"), "cookie normal")
            ui { it.testNew("$base/rien", true) }; Thread.sleep(2500)
            expect(!js("document.cookie").contains("secret") && js("localStorage.x") != "\"1\"", "onglet privé séparé", js("document.cookie"))
            expect(ui { a -> History(a).use { h -> h.find("/rien", 5).isEmpty() } }, "rien dans l'historique")
        } else say("onglets privés non pris en charge par cette WebView")
        expect(ui { a -> History(a).use { h -> h.find("/deux", 5).isNotEmpty() } }, "historique")
        ui { a -> a.testSelect(first) }
        open("$base/deux") // l'essai du cookie s'est fait dans cet onglet

        // Page plantée
        ui { a -> a.testCurrent!!.web!!.loadUrl("chrome://crash") }; Thread.sleep(3000)
        expect(until(15_000) { runCatching { js("document.title") }.getOrDefault("").contains("/deux") }, "page plantée rechargée", js("document.title"))

        // Barre d'adresse et suggestions, recherche dans la page, appui long sur un lien
        ui { a -> a.findViewById<android.widget.EditText>(R.id.address).apply { requestFocus(); setText("page") } }; shot("adresse")
        ui { a -> a.onBackPressedDispatcher.onBackPressed() }
        ui { it.testShow("recherche") }; Thread.sleep(500); shot("recherche"); ui { a -> a.onBackPressedDispatcher.onBackPressed() }; Thread.sleep(800)
        val at = IntArray(2); ui { a -> a.testCurrent!!.web!!.getLocationOnScreen(at) }
        ins.uiAutomation.executeShellCommand("input swipe ${at[0] + 300} ${at[1] + 220} ${at[0] + 300} ${at[1] + 220} 1200").close(); Thread.sleep(3000); shot("appui-long"); ui { it.testCloseAll() }

        // Écrans
        for (s in listOf("menu", "onglets", "parametres", "historique", "favoris", "nettoyage")) { ui { it.testShow(s) }; shot(s); ui { it.testCloseAll() } }

        navigation(base)

        // Vrais sites
        for ((name, url) in listOf("wikipedia" to "https://fr.wikipedia.org/wiki/Chat", "youtube" to "https://m.youtube.com/", "monde" to "https://www.lemonde.fr/", "injoignable" to "https://site-qui-nexiste-pas-plume.fr/", "github" to "https://github.com/soufeokr/Plume")) {
            val ok = open(url, 40_000); Thread.sleep(3000)
            say("SITE $name chargé=$ok titre=${js("document.title")} bloqués=${ui { it.testCurrent!!.blocked.get() }} sombre=${js("getComputedStyle(document.body).backgroundColor")}")
            shot(name)
        }
        say("H264 " + js("String(MediaSource.isTypeSupported('video/mp4; codecs=\"avc1.42E01E,mp4a.40.2\"'))"))
        say("AGENT " + js("navigator.userAgent") + " " + js("navigator.userAgentData?JSON.stringify(navigator.userAgentData.brands):''"))

        // Thème clair
        ui { a -> Storage(a).theme = "nacre" }; scene.recreate(); Thread.sleep(3000); ui { it.testShow("parametres") }; shot("nacre"); ui { it.testCloseAll() }
        ui { a -> a.testOpen(START_PAGE) }; Thread.sleep(1500); shot("nacre-accueil")

        say(if (failures.isEmpty()) "BILAN tout est bon" else "BILAN ${failures.size} échecs : ${failures.joinToString(" | ")}")
        check(failures.isEmpty()) { failures.joinToString("\n") }
    }
}
