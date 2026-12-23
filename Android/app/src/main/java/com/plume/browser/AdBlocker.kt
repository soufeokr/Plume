package com.plume.browser

import android.content.Context
import android.webkit.WebResourceRequest
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/**
 * Bloqueur de pubs et de pisteurs : les mêmes listes que Plume sur ordinateur (EasyList, EasyPrivacy, Liste FR), mises à
 * jour chaque semaine. Filtres d'adresse et filtres d'apparence, voir FilterSet.
 */
object AdBlocker {
    private val LISTS = linkedMapOf(
        "easylist" to "https://easylist.to/easylist/easylist.txt",
        "easyprivacy" to "https://easylist.to/easylist/easyprivacy.txt",
        "liste-fr" to "https://easylist-downloads.adblockplus.org/liste_fr.txt",
        "yoyo" to "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext",
    )
    private const val WEEK_MS = 7L * 24 * 3600 * 1000

    @Volatile private var set = FilterSet()
    private val ready = CountDownLatch(1)
    @Volatile private var started = false

    val count: Int get() = set.count

    fun init(context: Context) {
        if (started) return // écran recréé (changement de thème) : les filtres sont déjà là
        started = true
        val app = context.applicationContext
        thread(name = "filtres", priority = Thread.NORM_PRIORITY - 1) {
            try { rebuild(app) } finally { ready.countDown() }
            update(app, force = false)
        }
    }

    private fun folder(context: Context) = File(context.filesDir, "filtres").apply { mkdirs() }

    private fun rebuild(context: Context) {
        val next = FilterSet()
        runCatching { context.assets.open("blocklist-base.txt").bufferedReader().useLines(next::addList) }
        for (name in LISTS.keys) {
            val file = File(folder(context), "$name.txt")
            if (file.exists()) runCatching { file.bufferedReader().useLines(next::addList) }
        }
        next.freeze()
        set = next // remplacement d'un bloc
        File(context.filesDir, "blocklist.txt").delete() // liste des anciennes versions
    }

    /** Télécharge les listes de plus de 7 jours (toutes si force). Rend le nombre de listes mises à jour. */
    fun update(context: Context, force: Boolean): Int {
        var changed = 0
        for ((name, url) in LISTS) {
            val file = File(folder(context), "$name.txt")
            if (!force && file.exists() && System.currentTimeMillis() - file.lastModified() < WEEK_MS) continue
            runCatching {
                val conn = URL(url).openConnection() as HttpURLConnection
                conn.connectTimeout = 15000
                conn.readTimeout = 30000
                val tmp = File(file.path + ".tmp")
                conn.inputStream.use { input -> tmp.outputStream().use { input.copyTo(it) } }
                conn.disconnect()
                if (tmp.length() > 1000) { tmp.renameTo(file); changed++ } else tmp.delete() // réponse suspecte : ancienne liste gardée
            }
        }
        if (changed > 0) rebuild(context)
        return changed
    }

    /** Appelé sur les fils de la WebView. Au tout premier chargement, attend un peu que les filtres soient prêts. */
    fun shouldBlock(request: WebResourceRequest, pageHost: String?): Boolean {
        val host = request.url.host?.lowercase() ?: return false
        ready.await(2500, TimeUnit.MILLISECONDS)
        return set.shouldBlock(request.url.toString().lowercase(), host, pageHost?.lowercase(), typesOf(request))
    }

    /** Fenêtre surgissante vers une régie publicitaire. */
    fun shouldBlockPopup(url: String, host: String, pageHost: String?) =
        set.shouldBlock(url.lowercase(), host.lowercase(), pageHost?.lowercase(), RType.POPUP)

    fun cosmeticCss(pageHost: String, classes: List<String>, ids: List<String>) = set.cosmeticCss(pageHost.lowercase(), classes, ids)

    /** La WebView ne donne pas le type : déduit de l'en-tête Accept et de l'extension, plusieurs types si on hésite. */
    private fun typesOf(request: WebResourceRequest): Int {
        val accept = request.requestHeaders.entries.firstOrNull { it.key.equals("Accept", true) }?.value ?: ""
        val ext = request.url.lastPathSegment?.substringAfterLast('.', "")?.lowercase() ?: ""
        return when {
            accept.startsWith("text/html") -> RType.SUBDOCUMENT
            accept.startsWith("text/css") -> RType.STYLESHEET
            accept.startsWith("image/") -> RType.IMAGE
            ext == "js" || ext == "mjs" -> RType.SCRIPT
            ext in FONTS -> RType.FONT
            ext in MEDIA -> RType.MEDIA
            else -> RType.SCRIPT or RType.XHR or RType.PING or RType.MEDIA or RType.OTHER
        }
    }

    private val FONTS = setOf("woff", "woff2", "ttf", "otf")
    private val MEDIA = setOf("mp4", "webm", "m3u8", "ts", "mp3", "m4a", "aac", "ogg", "opus", "m4s")
}
