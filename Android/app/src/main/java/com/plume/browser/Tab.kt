package com.plume.browser

import android.graphics.Bitmap
import android.os.Bundle
import android.webkit.WebView
import androidx.webkit.ScriptHandler
import java.util.concurrent.atomic.AtomicInteger

const val INTERNAL = "file:///android_asset/"
const val START_PAGE = INTERNAL + "start.html"
const val ALERT_PAGE = INTERNAL + "alerte.html"

/** Un onglet. Sa vue web n'existe que s'il est ouvert depuis peu : un onglet déchargé ne coûte presque rien. */
class Tab(val isPrivate: Boolean) {
    var web: WebView? = null
    /** Historique de la vue déchargée. */
    var saved: Bundle? = null
    /** Adresse à charger quand l'onglet s'ouvrira. */
    var pendingUrl: String? = null
    var lastUrl = ""
    var title = ""
    var favicon: Bitmap? = null
    var thumb: Bitmap? = null
    var progress = 100
    var lastUsed = System.currentTimeMillis()
    var desktop = false
    /** Change à chaque page : les tâches d'une page quittée sont abandonnées. */
    var navigation = 0
    /** Page en http:// que Plume essaie en HTTPS. */
    var upgradedFrom: String? = null
    /** Adresse demandée, tant que la page n'a pas répondu. */
    var requested: String? = null
    var attempt = 0
    /** Redirections de suite remises en HTTPS : au-delà de quelques-unes, le site tourne en rond. */
    var upgrades = 0
    /** Site dont le certificat vient d'être refusé. */
    var badCertificate: String? = null
    /** Site qui a ouvert cet onglet (pop-up), jusqu'à sa première page. */
    var openerHost: String? = null
    var opener: Tab? = null
    val crashes = ArrayDeque<Long>()
    val scripts = ArrayList<ScriptHandler>()

    // Lus par les fils de la WebView
    @Volatile var pageHost: String? = null
    val blocked = AtomicInteger(0)

    /** Adresse affichée : vide pour la page d'accueil. */
    val url: String get() = (requested ?: lastUrl.ifEmpty { pendingUrl ?: "" }).takeUnless { it.startsWith(INTERNAL) } ?: ""
    val isHome: Boolean get() = url.isEmpty()
    val name: String get() = when {
        isHome -> if (isPrivate) "Onglet privé" else "Accueil"
        title.isNotBlank() -> title
        else -> Privacy.hostOf(url)?.removePrefix("www.") ?: url
    }
}
