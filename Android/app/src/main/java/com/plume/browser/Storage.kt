package com.plume.browser

import android.content.Context
import android.graphics.Bitmap
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

data class Favorite(val title: String, val url: String, val iconPath: String = "")

/**
 * Vrai si host est le domaine lui-même ou l'un de ses sous-domaines.
 * "news.example.com" correspond à "example.com", mais pas "myexample.com".
 */
fun hostMatches(host: String, domain: String): Boolean =
    host.equals(domain, ignoreCase = true) || host.endsWith(".$domain", ignoreCase = true)

/** Réglages, favoris et session, enregistrés sur le téléphone. */
class Storage(private val context: Context) {

    private val prefs = context.getSharedPreferences("plume", Context.MODE_PRIVATE)

    // ── Réglages ──
    var adBlock: Boolean
        get() = prefs.getBoolean("adblock", true)
        set(v) = prefs.edit().putBoolean("adblock", v).apply()

    var forceDark: Boolean
        get() = prefs.getBoolean("forceDark", false)
        set(v) = prefs.edit().putBoolean("forceDark", v).apply()

    /** Thème de l'interface (voir Themes.kt). */
    var theme: String
        get() = prefs.getString("theme", "rubis")!!
        set(v) = prefs.edit().putString("theme", v).apply()

    var searchUrl: String
        get() = prefs.getString("searchUrl", "https://search.brave.com/search?q=")!!
        set(v) = prefs.edit().putString("searchUrl", v).apply()

    var whitelist: Set<String>
        get() = prefs.getStringSet("whitelist", emptySet())!!.toSet()
        set(v) = prefs.edit().putStringSet("whitelist", v).apply()

    fun isWhitelisted(host: String?): Boolean {
        if (host.isNullOrEmpty()) return false
        return whitelist.any { hostMatches(host, it) }
    }

    // ── Favoris ──
    fun loadFavorites(): MutableList<Favorite> {
        val json = prefs.getString("favorites", "[]")!!
        return runCatching {
            val arr = JSONArray(json)
            MutableList(arr.length()) { i ->
                val o = arr.getJSONObject(i)
                Favorite(o.optString("title"), o.optString("url"), o.optString("icon"))
            }
        }.getOrDefault(mutableListOf())
    }

    fun saveFavorites(favs: List<Favorite>) {
        val arr = JSONArray()
        favs.forEach { arr.put(JSONObject().put("title", it.title).put("url", it.url).put("icon", it.iconPath)) }
        prefs.edit().putString("favorites", arr.toString()).apply()
    }

    fun saveIcon(url: String, icon: Bitmap?): String {
        if (icon == null) return ""
        return runCatching {
            val dir = File(context.filesDir, "icons").apply { mkdirs() }
            val file = File(dir, "${url.hashCode().toUInt()}.png")
            file.outputStream().use { icon.compress(Bitmap.CompressFormat.PNG, 100, it) }
            file.absolutePath
        }.getOrDefault("")
    }

    // ── Session (onglets ouverts) ──
    fun loadSession(): List<String> = runCatching {
        val arr = JSONArray(prefs.getString("session", "[]"))
        List(arr.length()) { arr.getString(it) }
    }.getOrDefault(emptyList())

    fun saveSession(urls: List<String>) {
        prefs.edit().putString("session", JSONArray(urls).toString()).apply()
    }
}
