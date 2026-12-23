package com.plume.browser

import android.net.Uri

/** Protections de la vie privée, identiques à celles de la version ordinateur (Windows/Privacy.cs). */
object Privacy {
    /** Les sites qui lisent navigator.globalPrivacyControl voient le refus du pistage. */
    const val GPC_SCRIPT =
        "try{Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:function(){return true},configurable:true});}catch(e){}"

    private val TRACKING = setOf(
        "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "twclid", "ttclid", "li_fat_id",
        "igshid", "igsh", "mc_cid", "mc_eid", "_hsenc", "_hsmi", "__hssc", "__hstc", "__hsfp", "hsctatracking",
        "mkt_tok", "oly_anon_id", "oly_enc_id", "vero_id", "_openstat", "rb_clickid", "s_cid", "srsltid", "si",
        "ref_src", "ref_url", "spm", "scm", "epik", "pk_campaign", "pk_kwd", "piwik_campaign", "piwik_kwd",
    )

    /** L'adresse sans ses paramètres de pistage, ou null s'il n'y en a pas. */
    fun stripTracking(url: String): String? {
        val q = url.indexOf('?')
        if (q < 0 || !isWeb(url)) return null
        val hash = url.indexOf('#').let { if (it < 0) url.length else it }
        if (hash < q) return null
        val host = hostOf(url) ?: return null
        // « si » ne sert au pistage que sur YouTube et Spotify
        val si = hostMatches(host, "youtube.com") || host == "youtu.be" || hostMatches(host, "spotify.com")
        val parts = url.substring(q + 1, hash).split('&').filter { it.isNotEmpty() }
        val kept = parts.filterNot {
            val name = it.substringBefore('=').lowercase()
            (name in TRACKING && (name != "si" || si)) || name.startsWith("utm_") || name.startsWith("stm_")
        }
        if (kept.size == parts.size) return null
        return url.substring(0, q) + (if (kept.isEmpty()) "" else "?" + kept.joinToString("&")) + url.substring(hash)
    }

    /** L'adresse en HTTPS, ou null s'il n'y a rien à changer (déjà en HTTPS, réseau local, port particulier). */
    fun toHttps(url: String): String? {
        if (!url.startsWith("http://", ignoreCase = true)) return null
        val host = hostOf(url) ?: return null
        val authority = url.substring(7).substringBefore('/').substringBefore('?').substringBefore('#')
        if (isLocal(host) || (authority.contains(':') && !authority.endsWith(":80"))) return null
        return "https://" + authority.removeSuffix(":80") + url.substring(7 + authority.length)
    }

    fun isLocal(host: String): Boolean {
        val h = host.trimEnd('.').lowercase()
        return '.' !in h || h.endsWith(".local") || h.endsWith(".lan") || h.endsWith(".home.arpa") || h.endsWith(".localhost") || Regex("^\\d{1,3}(\\.\\d{1,3}){3}$").matches(h)
    }

    fun isWeb(url: String) = url.startsWith("https://", true) || url.startsWith("http://", true)

    fun hostOf(url: String?): String? = url?.takeIf(::isWeb)?.substringAfter("://")?.substringBefore('/')?.substringBefore('?')
        ?.substringBefore('#')?.substringAfterLast('@')?.substringBefore(':')?.lowercase()?.takeIf { it.isNotEmpty() }

    /** Texte tapé dans la barre : une adresse, ou une recherche. */
    fun toUrl(text: String, search: String, encode: (String) -> String = Uri::encode): String = when {
        isWeb(text) && text.length > 8 -> text
        // Autre schéma (javascript:, file:…) : cherché, jamais ouvert, sauf « nom:port »
        Regex("^[a-zA-Z][a-zA-Z0-9+.-]*:.*").matches(text) && !Regex("^[^/\\s]+:\\d+(/.*)?$").matches(text) -> search + encode(text)
        text.startsWith("localhost") || Regex("^\\d{1,3}(\\.\\d{1,3}){3}(:\\d+)?(/.*)?$").matches(text) -> "http://$text"
        ' ' !in text && Regex("^[^/\\s]+\\.[a-zA-Z]{2,}(:\\d+)?([/?#].*)?$").matches(text) -> "https://$text"
        else -> search + encode(text)
    }
}
