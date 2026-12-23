package com.plume.browser

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FiltresTest {
    private fun set(vararg lines: String) = FilterSet().apply { lines.forEach(::addLine); freeze() }
    private fun FilterSet.blocks(url: String, page: String = "site.fr", type: Int = RType.SCRIPT) =
        shouldBlock(url.lowercase(), Privacy.hostOf(url)!!, page, type)

    @Test fun domaines() {
        val s = set("||pub.com^", "0.0.0.0 pisteur.net", "autre.org", "! commentaire", "[Adblock Plus 2.0]")
        assertTrue(s.blocks("https://pub.com/a.js")); assertTrue(s.blocks("https://x.y.pub.com/a.js"))
        assertTrue(s.blocks("https://pisteur.net/")); assertTrue(s.blocks("https://cdn.autre.org/"))
        assertFalse(s.blocks("https://nonpub.com/a.js")); assertFalse(s.blocks("https://site.fr/pub.com"))
    }

    @Test fun adressesEtOptions() {
        val s = set("||site.com/ads/", "/banniere-pub.", "||cdn.com^\$script,third-party", "|https://debut.", "fin.js|", "||ads.*.info^", "-pub-\$domain=a.fr|~b.a.fr")
        assertTrue(s.blocks("https://site.com/ads/x")); assertFalse(s.blocks("https://site.com/adsense/x"))
        assertTrue(s.blocks("https://n.fr/img/banniere-pub.png", type = RType.IMAGE))
        assertTrue(s.blocks("https://cdn.com/a.js")); assertFalse(s.blocks("https://cdn.com/a.png", type = RType.IMAGE)); assertFalse(s.blocks("https://cdn.com/a.js", page = "www.cdn.com"))
        assertTrue(s.blocks("https://debut.fr/")); assertTrue(s.blocks("https://z.fr/fin.js")); assertFalse(s.blocks("https://z.fr/fin.js?x"))
        assertTrue(s.blocks("https://ads.truc.info/x"))
        assertTrue(s.blocks("https://c.fr/x-pub-y", page = "www.a.fr")); assertFalse(s.blocks("https://c.fr/x-pub-y", page = "b.a.fr")); assertFalse(s.blocks("https://c.fr/x-pub-y"))
    }

    @Test fun exceptions() {
        val s = set("||pub.com^", "@@||pub.com/ok.js", "@@||libre.fr^\$document", "||force.com^\$important", "@@||force.com^", "||page.com^\$popup")
        assertFalse(s.blocks("https://pub.com/ok.js")); assertTrue(s.blocks("https://pub.com/non.js")); assertFalse(s.blocks("https://pub.com/non.js", page = "libre.fr"))
        assertTrue(s.blocks("https://force.com/a")); assertTrue(s.blocks("https://page.com/", type = RType.POPUP)); assertFalse(s.blocks("https://page.com/"))
    }

    @Test fun apparence() {
        val s = set("##.pub", "##.pub-large > div", "###banniere", "site.fr##.encart", "site.fr#@#.pub", "##div[data-pub]", "a.fr##.x:has-text(pub)", "@@||calme.fr^\$generichide")
        val css = s.cosmeticCss("www.site.fr", listOf("pub", "pub-large"), listOf("banniere"))
        assertTrue(css.contains(".encart{")); assertFalse(css.contains(".pub{")); assertTrue(css.contains(".pub-large > div{")); assertTrue(css.contains("#banniere{")); assertTrue(css.contains("div[data-pub]{"))
        assertEquals("", s.cosmeticCss("calme.fr", listOf("pub"), emptyList())); assertEquals("div[data-pub]{display:none!important}\n", s.cosmeticCss("a.fr", emptyList(), emptyList()))
    }

    @Test fun liens() {
        assertEquals("https://a.fr/p?id=3#x", Privacy.stripTracking("https://a.fr/p?utm_source=n&id=3&fbclid=z#x"))
        assertEquals("https://a.fr/p", Privacy.stripTracking("https://a.fr/p?gclid=1")); assertNull(Privacy.stripTracking("https://a.fr/p?si=3")); assertEquals("https://youtu.be/x", Privacy.stripTracking("https://youtu.be/x?si=3"))
        assertEquals("https://a.fr/x?y", Privacy.toHttps("http://a.fr/x?y")); assertEquals("https://a.fr/", Privacy.toHttps("http://a.fr:80/"))
        assertNull(Privacy.toHttps("https://a.fr/")); assertNull(Privacy.toHttps("http://192.168.1.1/")); assertNull(Privacy.toHttps("http://nas/")); assertNull(Privacy.toHttps("http://a.fr:8080/"))
        val go = { t: String -> Privacy.toUrl(t, "S:") { it } }
        assertEquals("https://a.fr/b", go("a.fr/b")); assertEquals("S:chat noir", go("chat noir")); assertEquals("S:javascript:alert(1)", go("javascript:alert(1)")); assertEquals("http://localhost:80", go("localhost:80")); assertEquals("S:file:///x", go("file:///x"))
        assertTrue(Updater.isNewer("0.0.240", "0.0.99")); assertFalse(Updater.isNewer("0.0.9", "0.0.9")); assertTrue(Updater.isNewer("1.0.0", "0.9.9"))
    }

    /** Les vraies listes si elles sont là (téléchargées par le workflow) : temps de lecture et vitesse. */
    @Test fun vraiesListes() {
        val dir = java.io.File(System.getenv("PLUME_LISTES") ?: return)
        val start = System.nanoTime()
        val s = FilterSet()
        dir.listFiles()!!.sorted().forEach { f -> f.bufferedReader().useLines(s::addList) }
        s.freeze()
        val read = (System.nanoTime() - start) / 1_000_000
        assertTrue("filtres : ${s.count}", s.count > 60_000)
        assertTrue(s.blocks("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js")); assertTrue(s.blocks("https://www.google-analytics.com/analytics.js")); assertTrue(s.blocks("https://securepubads.g.doubleclick.net/tag/js/gpt.js"))
        for (ok in listOf("https://upload.wikimedia.org/a.png", "https://www.youtube.com/s/player/base.js", "https://code.jquery.com/jquery.js", "https://github.githubassets.com/a.js")) assertFalse(ok, s.blocks(ok))
        val t = System.nanoTime()
        repeat(2000) { s.blocks("https://cdn.exemple$it.com/static/js/app.$it.bundle.js?v=$it") }
        println("LISTES ${s.count} filtres lus en $read ms ; ${(System.nanoTime() - t) / 2000 / 1000} µs par requête")
    }
}
