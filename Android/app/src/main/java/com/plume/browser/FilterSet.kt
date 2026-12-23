package com.plume.browser

/** Types de ressources, combinables : la WebView ne donne pas toujours le type exact d'une requête. */
object RType {
    const val SCRIPT = 1
    const val IMAGE = 2
    const val STYLESHEET = 4
    const val SUBDOCUMENT = 8
    const val XHR = 16
    const val MEDIA = 32
    const val FONT = 64
    const val WEBSOCKET = 128
    const val PING = 256
    const val OBJECT = 512
    const val OTHER = 1024
    const val DOCUMENT = 2048
    const val POPUP = 4096
    /** Sans précision, un filtre vaut pour tout sauf la page elle-même et les pop-ups. */
    const val ANY = 2047
}

/** Un filtre réseau (hors simple domaine, rangé à part). */
private class NetRule {
    var pattern = ""          // en minuscules, sans les ancres
    var startAnchor = false   // « |http… »
    var hostAnchor = false    // « ||ads.*.com »
    var endAnchor = false     // « …js| »
    var types = RType.ANY
    var party = 0             // 1 = tiers seulement, -1 = même site seulement
    var domains: Array<String>? = null
    var notDomains: Array<String>? = null
    var important = false
    var genericHide = false
    var elemHide = false
    var documentException = false
}

/**
 * Filtres au format d'Adblock Plus et d'uBlock Origin (EasyList, EasyPrivacy, Liste FR…). Même logique que
 * Windows/AdBlocker.cs : les domaines bloqués sont gardés sous forme d'empreintes de 64 bits, les filtres d'adresse sont
 * rangés par mot-clé. Construit une fois, puis lu sans verrou par les fils de la WebView.
 */
class FilterSet {
    private var hosts = LongArray(1024)
    private var hostCount = 0
    private val hostRules = HashMap<String, ArrayList<NetRule>>()
    private val hostExceptions = HashMap<String, ArrayList<NetRule>>()
    private val tokenRules = HashMap<String, ArrayList<NetRule>>()
    private val tokenExceptions = HashMap<String, ArrayList<NetRule>>()
    private val looseRules = ArrayList<NetRule>()
    private val looseExceptions = ArrayList<NetRule>()

    private val byClass = HashMap<String, ArrayList<String>>()
    private val byId = HashMap<String, ArrayList<String>>()
    private val generic = ArrayList<String>()
    private val specific = HashMap<String, ArrayList<String>>()
    private val specificExceptions = HashMap<String, HashSet<String>>()
    private val genericExceptions = HashSet<String>()
    private var genericCss = ""

    var count = 0
        private set

    // ───────── Lecture des listes ─────────

    fun addList(lines: Sequence<String>) = lines.forEach(::addLine)

    fun addLine(raw: String) {
        val line = raw.trim()
        if (line.length < 3 || line[0] == '!' || line[0] == '[') return
        if (line[0] == '#' && !line.startsWith("##") && !line.startsWith("#@#")) return // commentaire d'une liste « hosts »

        val sharp = line.indexOf('#')
        if (sharp >= 0 && sharp + 1 < line.length) {
            when {
                line.startsWith("##", sharp) -> return addCosmetic(line.substring(0, sharp), line.substring(sharp + 2), false)
                line.startsWith("#@#", sharp) -> return addCosmetic(line.substring(0, sharp), line.substring(sharp + 3), true)
                line.startsWith("#?#", sharp) || line.startsWith("#$#", sharp) || line.startsWith("#%#", sharp) -> return // syntaxes étendues
            }
        }

        // Format hosts : « 0.0.0.0 pub.com », ou un domaine seul
        if (line.none { it == '/' || it == '^' || it == '$' || it == '*' || it == '|' } && !line.startsWith("@@")) {
            val domain = line.substringBefore('#').trim().split(' ', '\t').last().lowercase()
            if (domain.isEmpty() || domain == "localhost" || domain == "0.0.0.0" || domain == "127.0.0.1" || '.' !in domain || ':' in domain) return
            addHost(domain)
            return
        }
        addNetwork(line)
    }

    private fun addHost(host: String) {
        if (hostCount == hosts.size) hosts = hosts.copyOf(hosts.size * 2)
        hosts[hostCount++] = fnv(host, 0)
        count++
    }

    private fun addNetwork(source: String) {
        var line = source
        val rule = NetRule()
        val exception = line.startsWith("@@")
        if (exception) line = line.substring(2)

        val isRegex = line.length > 2 && line.startsWith('/') && line.endsWith('/')
        val dollar = line.lastIndexOf('$')
        if (dollar >= 0 && !isRegex) {
            if (!parseOptions(line.substring(dollar + 1), rule)) return
            line = line.substring(0, dollar)
        }
        if (line.isEmpty() || line.length > 2 && line.startsWith('/') && line.endsWith('/')) return // expressions régulières : ignorées

        line = line.lowercase()
        if (line.startsWith("||")) { rule.hostAnchor = true; line = line.substring(2) }
        else if (line.startsWith('|')) { rule.startAnchor = true; line = line.substring(1) }
        if (line.endsWith('|')) { rule.endAnchor = true; line = line.dropLast(1) }
        while (line.startsWith('*') && !rule.hostAnchor && !rule.startAnchor) line = line.substring(1)
        if (line.isEmpty() && !rule.documentException && !rule.genericHide && !rule.elemHide) return

        if (rule.hostAnchor) {
            var end = 0
            while (end < line.length && line[end] !in "^/*:?|") end++
            val host = line.substring(0, end)
            val wildcard = end < line.length && line[end] == '*'
            if (host.isNotEmpty() && !wildcard && '.' in host) {
                rule.pattern = line.substring(end)
                rule.hostAnchor = false
                if (!exception && (rule.pattern.isEmpty() || rule.pattern == "^") && rule.types == RType.ANY && rule.party == 0 && !rule.important &&
                    rule.domains == null && rule.notDomains == null && !rule.endAnchor) return addHost(host)
                add(if (exception) hostExceptions else hostRules, host, rule)
                return
            }
        }

        rule.pattern = line
        val token = bestToken(line, rule.startAnchor || rule.hostAnchor)
        if (token != null) { add(if (exception) tokenExceptions else tokenRules, token, rule); return }
        (if (exception) looseExceptions else looseRules).add(rule)
        count++
    }

    private fun add(map: HashMap<String, ArrayList<NetRule>>, key: String, rule: NetRule) {
        map.getOrPut(key) { ArrayList(1) }.add(rule)
        count++
    }

    /** Faux si une option n'est pas prise en charge : le filtre est ignoré. */
    private fun parseOptions(text: String, rule: NetRule): Boolean {
        var include = 0
        var exclude = 0
        for (raw in text.split(',')) {
            val opt = raw.trim().lowercase()
            val not = opt.startsWith('~')
            val name = if (not) opt.substring(1) else opt
            val t = when (name) {
                "script" -> RType.SCRIPT
                "image" -> RType.IMAGE
                "stylesheet", "css" -> RType.STYLESHEET
                "subdocument", "frame" -> RType.SUBDOCUMENT
                "xmlhttprequest", "xhr" -> RType.XHR
                "media" -> RType.MEDIA
                "font" -> RType.FONT
                "websocket" -> RType.WEBSOCKET
                "ping", "beacon" -> RType.PING
                "object", "object-subrequest" -> RType.OBJECT
                "other" -> RType.OTHER
                "popup" -> RType.POPUP
                else -> 0
            }
            if (t != 0) { if (not) exclude = exclude or t else include = include or t; continue }
            when (name) {
                "third-party", "3p" -> rule.party = if (not) -1 else 1
                "first-party", "1p" -> rule.party = if (not) 1 else -1
                "important" -> rule.important = true
                "match-case" -> {}
                "document", "doc" -> rule.documentException = true
                "generichide", "ghide" -> rule.genericHide = true
                "elemhide", "ehide" -> rule.elemHide = true
                else -> {
                    // redirect, csp, removeparam… : un blocage simple casserait le site
                    if (!name.startsWith("domain=") && !name.startsWith("from=")) return false
                    val list = name.substringAfter('=').split('|').filter { it.isNotEmpty() }
                    val yes = list.filter { !it.startsWith('~') && '*' !in it }
                    val no = list.filter { it.startsWith('~') }.map { it.substring(1) }
                    if (yes.isEmpty() && no.isEmpty()) return false
                    if (yes.isNotEmpty()) rule.domains = yes.toTypedArray()
                    if (no.isNotEmpty()) rule.notDomains = no.toTypedArray()
                }
            }
        }
        if (include != 0 || exclude != 0) rule.types = (if (include != 0) include else RType.ANY) and exclude.inv()
        if (rule.documentException && include == 0) rule.types = RType.DOCUMENT // jamais en blocage d'une page entière
        return true
    }

    private fun bestToken(pattern: String, anchoredStart: Boolean): String? {
        var best: String? = null
        var i = 0
        while (i < pattern.length) {
            if (!isTokenChar(pattern[i])) { i++; continue }
            val start = i
            while (i < pattern.length && isTokenChar(pattern[i])) i++
            val leftOk = if (start > 0) pattern[start - 1] != '*' else anchoredStart
            val rightOk = i < pattern.length && pattern[i] != '*'
            if (leftOk && rightOk && i - start >= 2 && (best == null || i - start > best.length)) best = pattern.substring(start, i)
        }
        return best
    }

    // ───────── Filtres d'apparence ─────────

    private fun addCosmetic(domains: String, text: String, exception: Boolean) {
        val selector = text.trim()
        if (selector.isEmpty() || '{' in selector || '}' in selector || UNSUPPORTED.any { selector.contains(it, ignoreCase = true) }) return
        if (domains.isEmpty()) {
            if (exception) genericExceptions.add(selector) else { addGeneric(selector); count++ }
            return
        }
        for (raw in domains.split(',')) {
            val d = raw.trim().lowercase()
            if (d.isEmpty() || d.startsWith('~') || '*' in d) continue
            if (exception) specificExceptions.getOrPut(d) { HashSet() }.add(selector)
            else { specific.getOrPut(d) { ArrayList(2) }.add(selector); count++ }
        }
    }

    private fun addGeneric(selector: String) {
        // « .pub-banner > div » n'est utile que si la page contient la classe « pub-banner »
        if (selector.length > 1 && (selector[0] == '.' || selector[0] == '#')) {
            var i = 1
            while (i < selector.length && (selector[i].isLetterOrDigit() || selector[i] == '-' || selector[i] == '_')) i++
            if (i > 1 && (i == selector.length || selector[i] in " .:>+~[")) {
                (if (selector[0] == '.') byClass else byId).getOrPut(selector.substring(1, i)) { ArrayList(1) }.add(selector)
                return
            }
        }
        generic.add(selector)
    }

    fun freeze() {
        hosts = hosts.copyOf(hostCount).also { it.sort() }
        if (genericExceptions.isNotEmpty()) {
            generic.removeAll(genericExceptions)
            byClass.values.forEach { it.removeAll(genericExceptions) }
            byId.values.forEach { it.removeAll(genericExceptions) }
        }
        genericCss = css(generic)
    }

    /** Une règle par sélecteur : un sélecteur invalide n'annule pas les autres. */
    private fun css(selectors: Iterable<String>) = buildString {
        for (s in selectors) append(s).append("{display:none!important}\n")
    }

    fun cosmeticCss(pageHost: String, classes: Iterable<String>, ids: Iterable<String>): String {
        val url = "https://$pageHost/"
        if (exception(url, pageHost) { it.elemHide || it.documentException }) return ""
        val noGeneric = exception(url, pageHost) { it.genericHide }

        val excepted = HashSet<String>()
        val own = ArrayList<String>()
        suffixes(pageHost) { d ->
            specificExceptions[d]?.let(excepted::addAll)
            specific[d]?.let(own::addAll)
            false
        }
        val sb = StringBuilder(css(own.filter { it !in excepted }))
        if (!noGeneric) {
            sb.append(if (excepted.isEmpty()) genericCss else css(generic.filter { it !in excepted }))
            val found = ArrayList<String>()
            classes.forEach { c -> byClass[c]?.let(found::addAll) }
            ids.forEach { i -> byId[i]?.let(found::addAll) }
            sb.append(css(found.filter { it !in excepted }))
        }
        return sb.toString()
    }

    // ───────── Filtres réseau ─────────

    fun isBlockedHost(host: String): Boolean {
        var i = 0
        while (true) {
            val dot = host.indexOf('.', i)
            if (dot < 0) return false
            if (hosts.binarySearch(fnv(host, i)) >= 0) return true
            i = dot + 1
        }
    }

    /** url et noms de domaine en minuscules. types : les types possibles de cette requête. */
    fun shouldBlock(url: String, host: String, pageHost: String?, types: Int): Boolean {
        val thirdParty = pageHost == null || baseDomain(host) != baseDomain(pageHost)
        val blocked = isBlockedHost(host) && (types != RType.POPUP || thirdParty)
        var hit: NetRule? = null
        if (!blocked) {
            hit = find(url, host, pageHost, types, thirdParty, hostRules, tokenRules, looseRules, false, null) ?: return false
        }
        if (hit?.important == true) return true
        if (pageHost != null && exception("https://$pageHost/", pageHost) { it.documentException }) return false
        return find(url, host, pageHost, types, thirdParty, hostExceptions, tokenExceptions, looseExceptions, false) {
            !it.genericHide && !it.elemHide && !it.documentException
        } == null
    }

    private fun exception(url: String, host: String, kind: (NetRule) -> Boolean) =
        find(url, host, host, RType.DOCUMENT, false, hostExceptions, tokenExceptions, looseExceptions, true, kind) != null

    private fun find(
        url: String, host: String, pageHost: String?, types: Int, thirdParty: Boolean,
        hostMap: HashMap<String, ArrayList<NetRule>>, tokenMap: HashMap<String, ArrayList<NetRule>>, loose: ArrayList<NetRule>,
        anyType: Boolean, kind: ((NetRule) -> Boolean)?,
    ): NetRule? {
        val hostStart = url.indexOf(host)
        val hostEnd = if (hostStart < 0) 0 else hostStart + host.length
        var found: NetRule? = null
        suffixes(host) { d ->
            found = hostMap[d]?.firstOrNull { applies(it, types, thirdParty, pageHost, anyType, kind) && glob(url, hostEnd, it.pattern, it.endAnchor) }
            found != null
        }
        if (found != null) return found

        var i = 0
        while (i < url.length) {
            if (!isTokenChar(url[i])) { i++; continue }
            val start = i
            while (i < url.length && isTokenChar(url[i])) i++
            if (i - start < 2) continue
            tokenMap[url.substring(start, i)]?.firstOrNull { applies(it, types, thirdParty, pageHost, anyType, kind) && matches(it, url, hostStart, hostEnd) }
                ?.let { return it }
        }
        return loose.firstOrNull { applies(it, types, thirdParty, pageHost, anyType, kind) && matches(it, url, hostStart, hostEnd) }
    }

    private fun applies(r: NetRule, types: Int, thirdParty: Boolean, pageHost: String?, anyType: Boolean, kind: ((NetRule) -> Boolean)?): Boolean {
        if (kind != null && !kind(r)) return false
        if (!anyType && r.types and types == 0) return false
        if (r.party == 1 && !thirdParty || r.party == -1 && thirdParty) return false
        r.domains?.let { list -> if (pageHost == null || list.none { hostMatches(pageHost, it) }) return false }
        r.notDomains?.let { list -> if (pageHost != null && list.any { hostMatches(pageHost, it) }) return false }
        return true
    }

    private fun matches(r: NetRule, url: String, hostStart: Int, hostEnd: Int): Boolean {
        if (r.startAnchor) return glob(url, 0, r.pattern, r.endAnchor)
        if (r.hostAnchor) {
            if (hostStart < 0) return false
            for (p in hostStart until hostEnd)
                if ((p == hostStart || url[p - 1] == '.') && glob(url, p, r.pattern, r.endAnchor)) return true
            return false
        }
        var lit = 0
        while (lit < r.pattern.length && r.pattern[lit] != '*' && r.pattern[lit] != '^') lit++
        if (lit == 0) return url.indices.any { glob(url, it, r.pattern, r.endAnchor) }
        val head = r.pattern.substring(0, lit)
        var at = url.indexOf(head)
        while (at >= 0) {
            if (glob(url, at, r.pattern, r.endAnchor)) return true
            at = url.indexOf(head, at + 1)
        }
        return false
    }

    companion object {
        private val UNSUPPORTED = listOf(
            ":has-text(", ":-abp-", ":xpath(", ":upward(", ":remove(", ":style(", ":matches-", ":min-text-length(",
            ":watch-attr(", ":others(", ":remove-attr(", ":remove-class(", "+js(", ":contains(", ":nth-ancestor(",
        )
        private val SECOND_LEVEL = setOf("co", "com", "net", "org", "gov", "gouv", "ac", "edu", "ne", "or")

        /** Empreinte FNV-1a 64 bits de la fin du texte, à partir de from. */
        private fun fnv(s: String, from: Int): Long {
            var h = -3750763034362895579L
            for (i in from until s.length) h = (h xor s[i].code.toLong()) * 1099511628211L
            return h
        }

        private fun isTokenChar(c: Char) = c in 'a'..'z' || c in '0'..'9' || c == '%'
        private fun isSeparator(c: Char) = !(c.isLetterOrDigit() || c == '_' || c == '-' || c == '.' || c == '%')

        /** « * » = n'importe quoi, « ^ » = séparateur ou fin de l'adresse. */
        private fun glob(s: String, start: Int, p: String, endAnchor: Boolean): Boolean {
            var si = start
            var pi = 0
            var star = -1
            var mark = 0
            while (true) {
                if (pi == p.length) {
                    if (!endAnchor || si == s.length) return true
                } else if (p[pi] == '*') { star = pi++; mark = si; continue }
                else if (si < s.length && (if (p[pi] == '^') isSeparator(s[si]) else p[pi] == s[si])) { pi++; si++; continue }
                else if (si == s.length && p[pi] == '^') { pi++; continue }
                if (star >= 0 && mark < s.length) { pi = star + 1; si = ++mark; continue }
                return false
            }
        }

        /** a.b.site.com → a.b.site.com, b.site.com, site.com ; s'arrête quand each rend vrai. */
        private inline fun suffixes(host: String, each: (String) -> Boolean) {
            var i = 0
            while (true) {
                val dot = host.indexOf('.', i)
                if (dot < 0) return
                if (each(host.substring(i))) return
                i = dot + 1
            }
        }

        fun baseDomain(host: String): String {
            val parts = host.split('.')
            if (parts.size <= 2) return host
            val take = if (parts.last().length == 2 && parts[parts.size - 2] in SECOND_LEVEL) 3 else 2
            return parts.takeLast(take).joinToString(".")
        }
    }
}

/**
 * Vrai si host est le domaine lui-même ou l'un de ses sous-domaines.
 * "news.example.com" correspond à "example.com", mais pas "myexample.com".
 */
fun hostMatches(host: String, domain: String): Boolean =
    host.equals(domain, ignoreCase = true) || host.endsWith(".$domain", ignoreCase = true)
