package com.plume.browser

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import android.graphics.Bitmap
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File

data class Favorite(val title: String, val url: String, val iconPath: String = "")
data class SavedTab(val url: String, val title: String)
data class Visit(val url: String, val title: String, val time: Long)

/** Réglages, favoris et session, enregistrés sur le téléphone. */
class Storage(private val context: Context) {
    private val prefs = context.getSharedPreferences("plume", Context.MODE_PRIVATE)

    private fun flag(key: String, default: Boolean) = object : kotlin.properties.ReadWriteProperty<Any?, Boolean> {
        override fun getValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>) = prefs.getBoolean(key, default)
        override fun setValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>, value: Boolean) = prefs.edit().putBoolean(key, value).apply()
    }

    private fun text(key: String, default: String) = object : kotlin.properties.ReadWriteProperty<Any?, String> {
        override fun getValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>) = prefs.getString(key, default) ?: default
        override fun setValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>, value: String) = prefs.edit().putString(key, value).apply()
    }

    // ── Réglages ──
    var adBlock by flag("adblock", true)
    var forceDark by flag("forceDark", false)
    var httpsOnly by flag("httpsOnly", true)
    var cleanLinks by flag("cleanLinks", true)
    var restoreTabs by flag("restoreTabs", true)
    var autoUpdateCheck by flag("updateCheck", true)
    var theme by text("theme", "rubis")
    var wallpaper by text("wallpaper", "aurore")
    var searchUrl by text("searchUrl", "https://search.brave.com/search?q=")
    var textZoom: Int
        get() = prefs.getInt("textZoom", 100)
        set(v) = prefs.edit().putInt("textZoom", v).apply()
    var lastUpdateCheck: Long
        get() = prefs.getLong("lastUpdateCheck", 0)
        set(v) = prefs.edit().putLong("lastUpdateCheck", v).apply()
    var whitelist: Set<String>
        get() = prefs.getStringSet("whitelist", emptySet())!!.toSet()
        set(v) = prefs.edit().putStringSet("whitelist", v).apply()

    // ── Favoris ──
    fun loadFavorites(): MutableList<Favorite> = runCatching {
        val arr = JSONArray(prefs.getString("favorites", "[]"))
        MutableList(arr.length()) { i -> arr.getJSONObject(i).let { Favorite(it.optString("title"), it.optString("url"), it.optString("icon")) } }
    }.getOrDefault(mutableListOf())

    fun saveFavorites(favs: List<Favorite>) {
        val arr = JSONArray()
        favs.forEach { arr.put(JSONObject().put("title", it.title).put("url", it.url).put("icon", it.iconPath)) }
        prefs.edit().putString("favorites", arr.toString()).apply()
    }

    fun saveIcon(url: String, icon: Bitmap?): String {
        if (icon == null) return ""
        return runCatching {
            val file = File(File(context.filesDir, "icons").apply { mkdirs() }, "${url.hashCode().toUInt()}.png")
            file.outputStream().use { icon.compress(Bitmap.CompressFormat.PNG, 100, it) }
            file.absolutePath
        }.getOrDefault("")
    }

    // ── Session (onglets ouverts, hors onglets privés) ──
    fun loadSession(): List<SavedTab> = runCatching {
        val arr = JSONArray(prefs.getString("tabs", null) ?: prefs.getString("session", "[]"))
        List(arr.length()) { i ->
            when (val x = arr.get(i)) { is JSONObject -> SavedTab(x.getString("u"), x.optString("t")); else -> SavedTab(x.toString(), "") }
        }
    }.getOrDefault(emptyList())

    fun saveSession(tabs: List<SavedTab>, active: Int) {
        val arr = JSONArray()
        tabs.forEach { arr.put(JSONObject().put("u", it.url).put("t", it.title)) }
        prefs.edit().putString("tabs", arr.toString()).putInt("activeTab", active).remove("session").apply()
    }

    val activeTab: Int get() = prefs.getInt("activeTab", -1)

    // ── Sauvegarde : favoris et réglages dans un fichier ──
    fun export(): String {
        val favs = JSONArray()
        loadFavorites().forEach { f ->
            val icon = File(f.iconPath).takeIf { f.iconPath.isNotEmpty() && it.exists() }?.readBytes()?.let { Base64.encodeToString(it, Base64.NO_WRAP) } ?: ""
            favs.put(JSONObject().put("title", f.title).put("url", f.url).put("icon", icon))
        }
        val settings = JSONObject().put("adblock", adBlock).put("forceDark", forceDark).put("httpsOnly", httpsOnly).put("cleanLinks", cleanLinks)
            .put("restoreTabs", restoreTabs).put("theme", theme).put("wallpaper", wallpaper).put("searchUrl", searchUrl).put("textZoom", textZoom)
            .put("whitelist", JSONArray(whitelist.toList()))
        return JSONObject().put("plume", 1).put("favorites", favs).put("settings", settings).toString(1)
    }

    /** Ajoute les favoris du fichier (sans doublon) et reprend ses réglages. Rend le nombre de favoris ajoutés. */
    fun import(json: String): Int {
        val root = JSONObject(json)
        require(root.has("plume")) { "Ce fichier n'est pas une sauvegarde de Plume." }
        val favs = loadFavorites()
        var added = 0
        val arr = root.optJSONArray("favorites") ?: JSONArray()
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            val url = o.optString("url")
            if (!Privacy.isWeb(url) || favs.any { it.url == url }) continue
            val icon = runCatching { Base64.decode(o.optString("icon"), Base64.DEFAULT) }.getOrNull()?.takeIf { it.isNotEmpty() }
                ?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size) }
            favs.add(Favorite(o.optString("title", url), url, saveIcon(url, icon)))
            added++
        }
        saveFavorites(favs)
        root.optJSONObject("settings")?.let { s ->
            adBlock = s.optBoolean("adblock", adBlock); forceDark = s.optBoolean("forceDark", forceDark)
            httpsOnly = s.optBoolean("httpsOnly", httpsOnly); cleanLinks = s.optBoolean("cleanLinks", cleanLinks)
            restoreTabs = s.optBoolean("restoreTabs", restoreTabs); textZoom = s.optInt("textZoom", textZoom).coerceIn(50, 200)
            findTheme(s.optString("theme")).let { theme = it.key }
            s.optString("wallpaper").takeIf { w -> WALLPAPERS.any { it.first == w } }?.let { wallpaper = it }
            s.optString("searchUrl").takeIf { it in SEARCH_ENGINES.values }?.let { searchUrl = it }
            s.optJSONArray("whitelist")?.let { w -> whitelist = whitelist + List(w.length()) { w.getString(it) } }
        }
        return added
    }
}

val SEARCH_ENGINES = linkedMapOf(
    "Brave Search" to "https://search.brave.com/search?q=",
    "DuckDuckGo" to "https://duckduckgo.com/?q=",
    "Qwant" to "https://www.qwant.com/?q=",
    "Startpage" to "https://www.startpage.com/do/search?q=",
    "Ecosia" to "https://www.ecosia.org/search?q=",
    "Google" to "https://www.google.com/search?q=",
)

/** Une petite image en PNG, écrite dans une adresse data: (icônes de la page d'accueil). */
fun Bitmap.toDataUrl(): String {
    val out = ByteArrayOutputStream()
    compress(Bitmap.CompressFormat.PNG, 100, out)
    return "data:image/png;base64," + Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
}

/** Historique : une ligne par adresse, 90 jours au plus. Jamais les onglets privés. */
class History(context: Context) : SQLiteOpenHelper(context.applicationContext, "historique.db", null, 1) {
    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE visites(url TEXT PRIMARY KEY, titre TEXT NOT NULL, date INTEGER NOT NULL, fois INTEGER NOT NULL DEFAULT 1)")
        db.execSQL("CREATE INDEX par_date ON visites(date)")
    }

    override fun onUpgrade(db: SQLiteDatabase, old: Int, new: Int) {}

    fun add(url: String, title: String) {
        val v = ContentValues().apply { put("url", url); put("titre", title); put("date", System.currentTimeMillis()) }
        if (writableDatabase.insertWithOnConflict("visites", null, v, SQLiteDatabase.CONFLICT_IGNORE) == -1L)
            writableDatabase.execSQL("UPDATE visites SET titre=?, date=?, fois=fois+1 WHERE url=?", arrayOf(title, System.currentTimeMillis(), url))
    }

    fun title(url: String, title: String) = writableDatabase.execSQL("UPDATE visites SET titre=? WHERE url=?", arrayOf(title, url))
    fun remove(url: String) = writableDatabase.execSQL("DELETE FROM visites WHERE url=?", arrayOf(url))
    fun clear() = writableDatabase.execSQL("DELETE FROM visites")
    fun trim() = writableDatabase.execSQL("DELETE FROM visites WHERE date<?", arrayOf(System.currentTimeMillis() - 90L * 24 * 3600 * 1000))

    /** Les visites récentes, ou celles qui contiennent le texte (les plus fréquentes d'abord). */
    fun find(text: String, limit: Int): List<Visit> {
        val like = "%" + text.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%"
        val query = if (text.isEmpty()) "SELECT url,titre,date FROM visites ORDER BY date DESC LIMIT $limit"
        else "SELECT url,titre,date FROM visites WHERE url LIKE ? ESCAPE '\\' OR titre LIKE ? ESCAPE '\\' ORDER BY fois DESC, date DESC LIMIT $limit"
        return readableDatabase.rawQuery(query, if (text.isEmpty()) null else arrayOf(like, like)).use { c ->
            buildList { while (c.moveToNext()) add(Visit(c.getString(0), c.getString(1), c.getLong(2))) }
        }
    }
}
