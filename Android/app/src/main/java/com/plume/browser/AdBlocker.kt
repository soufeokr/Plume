package com.plume.browser

import android.content.Context
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import kotlin.concurrent.thread

/**
 * Bloqueur de pubs et de traqueurs par domaine.
 * Chaque requête est comparée à une liste de domaines (et à leurs sous-domaines).
 */
object AdBlocker {

    const val BLOCKLIST_URL =
        "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext"

    @Volatile
    private var domains: Set<String> = emptySet()

    val count: Int get() = domains.size

    fun init(context: Context) {
        val app = context.applicationContext
        thread(name = "adblock-init") {
            rebuild(app)
            updateIfNeeded(app)
        }
    }

    private fun cacheFile(context: Context) = File(context.filesDir, "blocklist.txt")

    private fun rebuild(context: Context) {
        val set = HashSet<String>(8192)
        runCatching {
            context.assets.open("blocklist-base.txt").bufferedReader().use { parse(it.readText(), set) }
        }
        val cache = cacheFile(context)
        if (cache.exists()) runCatching { parse(cache.readText(), set) }
        domains = set // remplacement atomique
    }

    /** Télécharge la liste complète si elle a plus de 7 jours. */
    private fun updateIfNeeded(context: Context) {
        val cache = cacheFile(context)
        val weekMs = 7L * 24 * 3600 * 1000
        if (cache.exists() && System.currentTimeMillis() - cache.lastModified() < weekMs) return

        runCatching {
            val conn = URL(BLOCKLIST_URL).openConnection() as HttpURLConnection
            conn.connectTimeout = 15000
            conn.readTimeout = 30000
            val text = conn.inputStream.bufferedReader().use { it.readText() }
            conn.disconnect()
            if (text.length > 1000) {
                cache.writeText(text)
                rebuild(context)
            }
        }
    }

    /** Accepte le format "hosts" (127.0.0.1 domaine) ou un domaine par ligne. */
    private fun parse(text: String, set: MutableSet<String>) {
        for (raw in text.lineSequence()) {
            val line = raw.substringBefore('#').trim()
            if (line.isEmpty()) continue
            val domain = line.split(Regex("\\s+")).last().lowercase()
            if (domain == "localhost" || domain == "0.0.0.0" || domain == "127.0.0.1" || '.' !in domain) continue
            set.add(domain)
        }
    }

    fun isBlocked(host: String?): Boolean {
        val set = domains
        if (host.isNullOrEmpty() || set.isEmpty()) return false

        // exemple : a.b.ads.com -> a.b.ads.com, b.ads.com, ads.com
        var h = host.lowercase()
        while (true) {
            if (h in set) return true
            val dot = h.indexOf('.')
            if (dot < 0) return false
            h = h.substring(dot + 1)
            if ('.' !in h) return false // on ne teste pas "com" seul
        }
    }
}
