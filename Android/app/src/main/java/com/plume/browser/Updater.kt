package com.plume.browser

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.os.Build
import org.json.JSONArray
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/** Une version plus récente de Plume, publiée sur GitHub. */
class Update(val version: String, val url: String, val size: Long, val sha256: String)

/** Mise à jour de Plume depuis les versions publiées, comme sur ordinateur. Android demande toujours l'accord avant d'installer. */
object Updater {
    const val ACTION = "com.plume.browser.INSTALLATION"

    fun currentVersion(context: Context): String = context.packageManager.getPackageInfo(context.packageName, 0).versionName ?: "0"

    fun isNewer(a: String, b: String): Boolean {
        val x = a.split('.').map { it.toIntOrNull() ?: 0 }
        val y = b.split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(x.size, y.size)) {
            val d = x.getOrElse(i) { 0 } - y.getOrElse(i) { 0 }
            if (d != 0) return d > 0
        }
        return false
    }

    private fun open(url: String) = (URL(url).openConnection() as HttpURLConnection).apply {
        connectTimeout = 15000; readTimeout = 30000; setRequestProperty("User-Agent", "Plume")
    }

    /** La version la plus récente si elle dépasse celle-ci, sinon null. À appeler hors du fil de l'interface. */
    fun check(context: Context): Update? {
        val conn = open(BuildConfig.RELEASES).apply { setRequestProperty("Accept", "application/vnd.github+json") }
        if (conn.responseCode != 200) error("GitHub a répondu ${conn.responseCode}. Réessaie plus tard.")
        val list = JSONArray(conn.inputStream.bufferedReader().use { it.readText() })
        var best: Update? = null
        for (i in 0 until list.length()) {
            val release = list.getJSONObject(i)
            if (release.optBoolean("draft") || release.optBoolean("prerelease")) continue
            val version = release.getString("tag_name").removePrefix("v")
            if (!Regex("\\d+\\.\\d+\\.\\d+").matches(version) || !isNewer(version, best?.version ?: currentVersion(context))) continue
            val assets = release.getJSONArray("assets")
            for (k in 0 until assets.length()) {
                val asset = assets.getJSONObject(k)
                if (!asset.getString("name").endsWith("-android.apk")) continue
                best = Update(version, asset.getString("browser_download_url"), asset.getLong("size"), asset.optString("digest").removePrefix("sha256:"))
            }
        }
        return best
    }

    /** Télécharge l'APK et vérifie son empreinte. */
    fun download(context: Context, update: Update, progress: (Int) -> Unit): File {
        check(Regex("[0-9a-f]{64}").matches(update.sha256)) { "Cette version n'a pas d'empreinte : mise à jour refusée." }
        val file = File(context.cacheDir, "plume-${update.version}.apk")
        context.cacheDir.listFiles { f -> f.name.startsWith("plume-") && f.name.endsWith(".apk") }?.forEach { it.delete() }
        val digest = MessageDigest.getInstance("SHA-256")
        open(update.url).inputStream.use { input ->
            file.outputStream().use { out ->
                val buffer = ByteArray(1 shl 16)
                var total = 0L
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    out.write(buffer, 0, n); digest.update(buffer, 0, n); total += n
                    if (update.size > 0) progress((total * 100 / update.size).toInt())
                }
            }
        }
        val sha = digest.digest().joinToString("") { "%02x".format(it) }
        if (sha != update.sha256) { file.delete(); error("Le fichier reçu ne correspond pas à la version publiée.") }
        return file
    }

    /** Au démarrage : l'APK d'une mise à jour déjà faite ne sert plus. */
    fun clean(context: Context) { context.cacheDir.listFiles { f -> f.name.startsWith("plume-") && f.name.endsWith(".apk") }?.forEach { it.delete() } }

    /** L'APK a la même signature que Plume : sinon Android refuse de l'installer par-dessus. */
    fun sameSignature(context: Context, apk: File): Boolean = runCatching {
        fun certs(info: android.content.pm.PackageInfo?): Set<String> {
            @Suppress("DEPRECATION")
            val list = if (Build.VERSION.SDK_INT >= 28) info?.signingInfo?.apkContentsSigners else info?.signatures
            return list.orEmpty().map { it.toCharsString() }.toSet()
        }
        @Suppress("DEPRECATION")
        val flag = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val mine = certs(context.packageManager.getPackageInfo(context.packageName, flag))
        val theirs = certs(context.packageManager.getPackageArchiveInfo(apk.path, flag))
        mine.isNotEmpty() && mine == theirs
    }.getOrDefault(false)

    fun install(context: Context, apk: File) {
        val installer = context.packageManager.packageInstaller
        val id = installer.createSession(PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL))
        installer.openSession(id).use { session ->
            session.openWrite("plume", 0, apk.length()).use { out -> apk.inputStream().use { it.copyTo(out) }; session.fsync(out) }
            // Réponse vers un récepteur interne à Plume : une autre appli ne peut pas se faire passer pour Android
            val intent = Intent(ACTION).setPackage(context.packageName)
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
            session.commit(PendingIntent.getBroadcast(context, id, intent, flags).intentSender)
        }
    }
}
