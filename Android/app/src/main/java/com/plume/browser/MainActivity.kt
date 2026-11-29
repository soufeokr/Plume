package com.plume.browser

import android.annotation.SuppressLint
import android.app.AlertDialog
import android.app.DownloadManager
import android.content.ActivityNotFoundException
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.Message
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.webkit.CookieManager
import android.webkit.URLUtil
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.BaseAdapter
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageButton
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.PopupMenu
import android.widget.ProgressBar
import android.widget.Switch
import android.widget.TextView
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.addCallback
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.view.GravityCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.drawerlayout.widget.DrawerLayout
import androidx.webkit.WebSettingsCompat
import androidx.webkit.WebViewFeature
import java.io.ByteArrayInputStream
import java.io.File
import java.util.concurrent.atomic.AtomicInteger

/** Un onglet : sa vue web et son compteur de blocage. */
class Tab(val webView: WebView) {
    @Volatile var pageHost: String? = null
    val blocked = AtomicInteger(0)
    var title = "Nouvel onglet"
    var favicon: Bitmap? = null
    var progress = 100
    /** Adresse à charger plus tard (onglets restaurés : chargés seulement quand on les ouvre). */
    var pendingUrl: String? = null

    val url: String
        get() {
            val u = webView.url ?: pendingUrl ?: return ""
            return if (u.startsWith(MainActivity.START_PAGE)) "" else u
        }
}

class MainActivity : ComponentActivity() {

    companion object {
        const val START_PAGE = "file:///android_asset/start.html"

        val SEARCH_ENGINES = linkedMapOf(
            "Brave Search" to "https://search.brave.com/search?q=",
            "DuckDuckGo" to "https://duckduckgo.com/?q=",
            "Qwant" to "https://www.qwant.com/?q=",
            "Startpage" to "https://www.startpage.com/do/search?q=",
            "Ecosia" to "https://www.ecosia.org/search?q=",
            "Google" to "https://www.google.com/search?q=",
        )
    }

    private lateinit var storage: Storage
    private lateinit var drawer: DrawerLayout
    private lateinit var address: EditText
    private lateinit var shield: TextView
    private lateinit var tabCount: TextView
    private lateinit var progress: ProgressBar
    private lateinit var webContainer: FrameLayout
    private lateinit var favList: ListView
    private lateinit var favEmpty: TextView
    private lateinit var btnAddFavorite: TextView

    private val tabs = mutableListOf<Tab>()
    private var current: Tab? = null
    private lateinit var favorites: MutableList<Favorite>

    // Lus depuis les fils d'arrière-plan du bloqueur : copies "volatiles" des réglages
    @Volatile private var adBlockOn = true
    @Volatile private var whitelist: Set<String> = emptySet()

    // Plein écran vidéo
    private var customView: View? = null
    private var customViewCallback: WebChromeClient.CustomViewCallback? = null

    // Envoi de fichiers (<input type="file">)
    private var fileCallback: ValueCallback<Array<Uri>>? = null
    private val fileChooser = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        fileCallback?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(result.resultCode, result.data))
        fileCallback = null
    }

    // ───────────────────────── Démarrage ─────────────────────────

    override fun onCreate(savedInstanceState: Bundle?) {
        // Le thème doit être choisi avant la création des vues
        val plumeTheme = findTheme(Storage(this).theme)
        setTheme(plumeTheme.style)
        if (plumeTheme.isLight) enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT),
        ) else enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        // Laisse la place aux barres système et au clavier
        ViewCompat.setOnApplyWindowInsetsListener(findViewById(R.id.root)) { v, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.ime())
            v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            WindowInsetsCompat.CONSUMED
        }

        storage = Storage(this)
        adBlockOn = storage.adBlock
        whitelist = storage.whitelist
        favorites = storage.loadFavorites()
        AdBlocker.init(this)

        drawer = findViewById(R.id.drawer)
        address = findViewById(R.id.address)
        shield = findViewById(R.id.shield)
        tabCount = findViewById(R.id.tabCount)
        progress = findViewById(R.id.progress)
        webContainer = findViewById(R.id.webContainer)
        favList = findViewById(R.id.favList)
        favEmpty = findViewById(R.id.favEmpty)
        btnAddFavorite = findViewById(R.id.btnAddFavorite)

        setupToolbar()
        setupSidePanel()
        setupBackButton()

        // Onglets de la session précédente (chargés à la demande pour rester léger)
        val session = storage.loadSession()
        session.forEach { addTab(null, select = false).pendingUrl = it }
        if (tabs.isNotEmpty()) selectTab(tabs.last())

        if (!handleIntent(intent) && tabs.isEmpty()) addTab(startUrl())
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    /** Ouvre un lien ou une recherche reçus d'une autre appli. */
    private fun handleIntent(intent: Intent?): Boolean {
        val url = when (intent?.action) {
            // Une autre appli ne peut ouvrir que des adresses web (pas de fichier, de javascript:…)
            Intent.ACTION_VIEW -> intent.dataString?.takeIf { isWebUrl(it) }
            Intent.ACTION_WEB_SEARCH -> intent.getStringExtra("query")?.let { toUrl(it) }
            else -> null
        } ?: return false
        addTab(url)
        return true
    }

    override fun onPause() {
        super.onPause()
        storage.saveSession(tabs.map { it.url }.filter { it.startsWith("http") })
        current?.webView?.onPause()
        CookieManager.getInstance().flush()
    }

    override fun onResume() {
        super.onResume()
        current?.webView?.onResume()
    }

    override fun onDestroy() {
        tabs.forEach { it.webView.destroy() }
        super.onDestroy()
    }

    private fun startUrl(): String {
        val t = findTheme(storage.theme)
        return "$START_PAGE?s=${Uri.encode(storage.searchUrl)}&a=${Uri.encode(t.accent)}" +
            "&bg=${Uri.encode(t.bgDeep)}&in=${Uri.encode(t.bgInput)}&bd=${Uri.encode(t.border)}" +
            "&tx=${Uri.encode(t.textMain)}&dm=${Uri.encode(t.textDim)}&l=${if (t.isLight) 1 else 0}"
    }

    /** Couleur du thème actuel (attributs plume* de themes.xml). */
    private fun themeColor(attr: Int): Int {
        val value = android.util.TypedValue()
        theme.resolveAttribute(attr, value, true)
        return value.data
    }

    private fun chooseTheme() {
        val current = THEMES.indexOf(findTheme(storage.theme))
        AlertDialog.Builder(this)
            .setTitle("Thème")
            .setSingleChoiceItems(THEMES.map { it.name }.toTypedArray(), current) { dialog, which ->
                dialog.dismiss()
                if (which == current) return@setSingleChoiceItems
                storage.theme = THEMES[which].key
                // Recrée l'écran avec les nouvelles couleurs (les onglets sont rouverts depuis la session)
                recreate()
            }
            .show()
    }

    // ───────────────────────── Onglets ─────────────────────────

    private fun addTab(url: String?, select: Boolean = true): Tab {
        val tab = Tab(createWebView())
        tab.webView.webViewClient = PlumeClient(tab)
        tab.webView.webChromeClient = PlumeChromeClient(tab)
        tabs.add(tab)
        if (url != null) tab.webView.loadUrl(url)
        if (select) selectTab(tab)
        updateUi()
        return tab
    }

    private fun selectTab(tab: Tab) {
        if (current != tab) {
            current?.webView?.onPause() // l'onglet caché arrête ses animations
            current = tab
            webContainer.removeAllViews()
            webContainer.addView(tab.webView, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
            tab.webView.onResume()
        }
        tab.pendingUrl?.let { tab.pendingUrl = null; tab.webView.loadUrl(it) }
        updateUi()
    }

    private fun closeTab(tab: Tab) {
        val index = tabs.indexOf(tab)
        if (index < 0) return
        tabs.removeAt(index)
        if (tab == current) {
            current = null
            webContainer.removeAllViews()
        }
        tab.webView.destroy()

        when {
            tabs.isEmpty() -> addTab(startUrl())
            current == null -> selectTab(tabs[minOf(index, tabs.size - 1)])
            else -> updateUi()
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun createWebView() = WebView(this).apply {
        setBackgroundColor(themeColor(R.attr.plumeBgDeep))
        settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            loadWithOverviewMode = true
            useWideViewPort = true
            builtInZoomControls = true
            displayZoomControls = false
            setSupportZoom(true)
            setSupportMultipleWindows(true)          // liens target=_blank -> nouvel onglet
            javaScriptCanOpenWindowsAutomatically = false // pas de pop-ups automatiques
            mediaPlaybackRequiresUserGesture = true  // pas de vidéo qui démarre toute seule
        }
        applyDark(this)
        setDownloadListener { url, userAgent, contentDisposition, mimeType, _ ->
            download(url, userAgent, contentDisposition, mimeType)
        }
    }

    private fun applyDark(webView: WebView) {
        // Les sites qui ont un thème sombre l'affichent toujours (le thème de l'appli est sombre).
        // Cette option assombrit en plus les sites qui n'en ont pas.
        if (WebViewFeature.isFeatureSupported(WebViewFeature.ALGORITHMIC_DARKENING)) {
            WebSettingsCompat.setAlgorithmicDarkeningAllowed(webView.settings, storage.forceDark)
        }
    }

    // ───────────────────────── Comportement des pages ─────────────────────────

    private inner class PlumeClient(private val tab: Tab) : WebViewClient() {

        /** Appelé pour chaque ressource (image, script, iframe…), sur un fil d'arrière-plan. */
        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
            if (!adBlockOn || request.isForMainFrame) return null
            if (isWhitelisted(tab.pageHost)) return null
            if (!AdBlocker.isBlocked(request.url.host)) return null

            tab.blocked.incrementAndGet()
            view.post { if (tab == current) updateShield() }
            return WebResourceResponse("text/plain", "utf-8", ByteArrayInputStream(ByteArray(0)))
        }

        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            val uri = request.url
            return when (uri.scheme?.lowercase()) {
                "http", "https", "about" -> false
                // Seule la page de nouvel onglet de Plume est un fichier local
                "file" -> !uri.toString().startsWith("file:///android_asset/")
                "intent" -> {
                    // Liens "ouvrir dans l'appli" (YouTube, Maps…), seulement après un vrai toucher :
                    // une page ne peut pas lancer une appli toute seule
                    if (!request.hasGesture()) return true
                    runCatching {
                        val intent = Intent.parseUri(uri.toString(), Intent.URI_INTENT_SCHEME)
                        intent.addCategory(Intent.CATEGORY_BROWSABLE)
                        intent.component = null
                        intent.selector = null
                        try {
                            startActivity(intent)
                        } catch (e: ActivityNotFoundException) {
                            // Page de secours du lien : seulement une adresse web
                            intent.getStringExtra("browser_fallback_url")
                                ?.takeIf { isWebUrl(it) }
                                ?.let { view.loadUrl(it) }
                        }
                    }
                    true
                }
                // data:, javascript:, content:… : jamais ouverts en page principale
                "data", "javascript", "vbscript", "content", "blob" -> true
                else -> { // mailto:, tel:, market:…, seulement après un vrai toucher
                    if (request.hasGesture()) runCatching {
                        startActivity(Intent(Intent.ACTION_VIEW, uri).addCategory(Intent.CATEGORY_BROWSABLE))
                    }
                    true
                }
            }
        }

        override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
            tab.pageHost = Uri.parse(url).host
            tab.blocked.set(0)
            tab.favicon = favicon
            if (tab == current) updateUi()
        }

        override fun onPageFinished(view: WebView, url: String) {
            if (tab == current) updateUi()
        }

        override fun doUpdateVisitedHistory(view: WebView, url: String, isReload: Boolean) {
            if (tab == current) updateUi()
        }
    }

    private inner class PlumeChromeClient(private val tab: Tab) : WebChromeClient() {

        override fun onProgressChanged(view: WebView, newProgress: Int) {
            tab.progress = newProgress
            if (tab == current) updateProgress()
        }

        override fun onReceivedTitle(view: WebView, title: String?) {
            tab.title = title?.takeIf { it.isNotBlank() } ?: "Sans titre"
        }

        override fun onReceivedIcon(view: WebView, icon: Bitmap?) {
            tab.favicon = icon
        }

        /** Le site ouvre un lien dans une nouvelle fenêtre : on crée un onglet. */
        override fun onCreateWindow(view: WebView, isDialog: Boolean, isUserGesture: Boolean, resultMsg: Message): Boolean {
            if (!isUserGesture) return false // bloque les pop-ups non demandées
            val newTab = addTab(null)
            (resultMsg.obj as WebView.WebViewTransport).webView = newTab.webView
            resultMsg.sendToTarget()
            return true
        }

        override fun onCloseWindow(window: WebView) {
            tabs.firstOrNull { it.webView == window }?.let { closeTab(it) }
        }

        override fun onShowCustomView(view: View, callback: CustomViewCallback) = enterFullscreen(view, callback)
        override fun onHideCustomView() = exitFullscreen()

        override fun onShowFileChooser(
            webView: WebView, filePathCallback: ValueCallback<Array<Uri>>, params: FileChooserParams,
        ): Boolean {
            fileCallback?.onReceiveValue(null)
            fileCallback = filePathCallback
            return try {
                fileChooser.launch(params.createIntent())
                true
            } catch (e: ActivityNotFoundException) {
                fileCallback = null
                false
            }
        }
    }

    private fun isWhitelisted(host: String?): Boolean {
        if (host.isNullOrEmpty()) return false
        return whitelist.any { hostMatches(host, it) }
    }

    // ───────────────────────── Plein écran vidéo ─────────────────────────

    private fun enterFullscreen(view: View, callback: WebChromeClient.CustomViewCallback) {
        if (customView != null) { callback.onCustomViewHidden(); return }
        customView = view
        customViewCallback = callback
        view.setBackgroundColor(Color.BLACK)
        (window.decorView as FrameLayout).addView(
            view, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
        )
        WindowCompat.getInsetsController(window, window.decorView).apply {
            hide(WindowInsetsCompat.Type.systemBars())
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    private fun exitFullscreen() {
        val view = customView ?: return
        (window.decorView as FrameLayout).removeView(view)
        WindowCompat.getInsetsController(window, window.decorView).show(WindowInsetsCompat.Type.systemBars())
        customViewCallback?.onCustomViewHidden()
        customView = null
        customViewCallback = null
    }

    // ───────────────────────── Téléchargements ─────────────────────────

    private fun download(url: String, userAgent: String, contentDisposition: String?, mimeType: String?) {
        try {
            val name = URLUtil.guessFileName(url, contentDisposition, mimeType)
            val request = DownloadManager.Request(Uri.parse(url)).apply {
                setMimeType(mimeType)
                CookieManager.getInstance().getCookie(url)?.let { addRequestHeader("Cookie", it) }
                addRequestHeader("User-Agent", userAgent)
                setTitle(name)
                setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, name)
                }
            }
            (getSystemService(DOWNLOAD_SERVICE) as DownloadManager).enqueue(request)
            toast("Téléchargement : $name")
        } catch (e: Exception) {
            // Repli : on confie le lien à une autre appli
            runCatching { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }
        }
    }

    // ───────────────────────── Barre d'outils ─────────────────────────

    private fun setupToolbar() {
        address.setOnEditorActionListener { _, actionId, event ->
            val enter = event?.keyCode == KeyEvent.KEYCODE_ENTER && event.action == KeyEvent.ACTION_DOWN
            if (actionId == EditorInfo.IME_ACTION_GO || enter) {
                val text = address.text.toString().trim()
                if (text.isNotEmpty()) current?.webView?.loadUrl(toUrl(text))
                hideKeyboard()
                true
            } else false
        }
        address.setOnFocusChangeListener { _, hasFocus -> if (!hasFocus) updateUi() }

        findViewById<ImageButton>(R.id.btnFavorites).setOnClickListener { drawer.openDrawer(GravityCompat.START) }
        findViewById<View>(R.id.btnTabs).setOnClickListener { showTabSwitcher() }
        findViewById<View>(R.id.btnTabs).setOnLongClickListener { addTab(startUrl()); true }
        findViewById<ImageButton>(R.id.btnMore).setOnClickListener { showMenu(it) }
        shield.setOnClickListener { showShieldInfo() }
    }

    private fun updateUi() {
        val tab = current ?: return
        if (!address.hasFocus()) address.setText(tab.url)
        tabCount.text = if (tabs.size < 100) tabs.size.toString() else ":D"
        updateShield()
        updateProgress()
    }

    private fun updateShield() {
        val tab = current ?: return
        val on = adBlockOn && !isWhitelisted(tab.pageHost)
        shield.text = if (on) tab.blocked.get().toString() else "off"
        shield.alpha = if (on) 1f else 0.5f
    }

    private fun updateProgress() {
        val p = current?.progress ?: 100
        progress.progress = p
        progress.visibility = if (p in 1..99) View.VISIBLE else View.INVISIBLE
    }

    private fun hideKeyboard() {
        (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(address.windowToken, 0)
        address.clearFocus()
        current?.webView?.requestFocus()
    }

    private fun isWebUrl(text: String) = Regex("^https?://.+", RegexOption.IGNORE_CASE).matches(text)

    /** Transforme le texte tapé en adresse, ou en recherche. */
    private fun toUrl(text: String): String = when {
        isWebUrl(text) -> text
        // Autre schéma (javascript:, file:, data:…) : on le cherche au lieu de l'ouvrir
        // (sauf « nom:port », ex. localhost:8080)
        Regex("^[a-zA-Z][a-zA-Z0-9+.-]*:.*").matches(text) && !Regex("^[^/\\s]+:\\d+(/.*)?$").matches(text) ->
            storage.searchUrl + Uri.encode(text)
        text.startsWith("localhost") || Regex("^\\d{1,3}(\\.\\d{1,3}){3}(:\\d+)?(/.*)?$").matches(text) -> "http://$text"
        ' ' !in text && Regex("^[^/\\s]+\\.[a-zA-Z]{2,}(:\\d+)?(/.*)?$").matches(text) -> "https://$text"
        else -> storage.searchUrl + Uri.encode(text)
    }

    private fun showMenu(anchor: View) {
        val tab = current
        val menu = PopupMenu(this, anchor)
        menu.menu.add(0, 1, 0, "Nouvel onglet")
        menu.menu.add(0, 2, 1, "Page suivante").isEnabled = tab?.webView?.canGoForward() == true
        menu.menu.add(0, 3, 2, "Actualiser")
        menu.menu.add(0, 4, 3, "Partager").isEnabled = tab?.url?.isNotEmpty() == true
        menu.menu.add(0, 5, 4, "Moteur de recherche…")
        menu.menu.add(0, 6, 5, "Thème…")
        menu.setOnMenuItemClickListener {
            when (it.itemId) {
                1 -> addTab(startUrl())
                2 -> tab?.webView?.goForward()
                3 -> tab?.webView?.reload()
                4 -> tab?.let { t ->
                    startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).apply {
                        type = "text/plain"
                        putExtra(Intent.EXTRA_TEXT, t.url)
                        putExtra(Intent.EXTRA_SUBJECT, t.title)
                    }, "Partager"))
                }
                5 -> chooseSearchEngine()
                6 -> chooseTheme()
            }
            true
        }
        menu.show()
    }

    private fun chooseSearchEngine() {
        val names = SEARCH_ENGINES.keys.toTypedArray()
        val selected = SEARCH_ENGINES.values.indexOf(storage.searchUrl)
        AlertDialog.Builder(this)
            .setTitle("Moteur de recherche")
            .setSingleChoiceItems(names, selected) { dialog, which ->
                storage.searchUrl = SEARCH_ENGINES.getValue(names[which])
                dialog.dismiss()
            }
            .show()
    }

    private fun showShieldInfo() {
        val tab = current ?: return
        val host = tab.pageHost?.removePrefix("www.")
        val builder = AlertDialog.Builder(this).setTitle("Bloqueur de pubs")

        if (!adBlockOn) {
            builder.setMessage("Le bloqueur est désactivé.\nTu peux le réactiver dans le panneau des favoris.")
        } else {
            val whitelisted = isWhitelisted(tab.pageHost)
            builder.setMessage(
                if (whitelisted) "Désactivé sur $host."
                else "${tab.blocked.get()} pubs et traqueurs bloqués sur cette page.\n" +
                        "${AdBlocker.count} domaines dans la liste."
            )
            if (host != null) {
                builder.setPositiveButton(if (whitelisted) "Réactiver sur ce site" else "Désactiver sur ce site") { _, _ ->
                    val set = storage.whitelist.toMutableSet()
                    if (whitelisted) set.removeAll { hostMatches(tab.pageHost!!, it) } else set.add(host)
                    storage.whitelist = set
                    whitelist = set
                    tab.webView.reload()
                }
            }
        }
        builder.setNegativeButton("Fermer", null).show()
    }

    // ───────────────────────── Liste des onglets ─────────────────────────

    private fun showTabSwitcher() {
        lateinit var dialog: AlertDialog
        val list = ListView(this).apply { divider = null }
        val adapter = object : BaseAdapter() {
            override fun getCount() = tabs.size
            override fun getItem(position: Int) = tabs[position]
            override fun getItemId(position: Int) = position.toLong()
            override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
                val tab = tabs[position]
                val row = listRow(iconView(tab.favicon, tab.url), tab.title, highlight = tab == current)
                row.addView(ImageButton(this@MainActivity).apply {
                    setImageResource(R.drawable.ic_close)
                    setBackgroundResource(R.drawable.item_bg)
                    contentDescription = "Fermer"
                    layoutParams = LinearLayout.LayoutParams(dp(40), dp(40))
                    setOnClickListener {
                        closeTab(tab)
                        notifyDataSetChanged()
                        dialog.setTitle("Onglets (${tabs.size})")
                    }
                })
                row.setOnClickListener { selectTab(tab); dialog.dismiss() }
                return row
            }
        }
        list.adapter = adapter
        dialog = AlertDialog.Builder(this)
            .setTitle("Onglets (${tabs.size})")
            .setView(list)
            .setPositiveButton("Nouvel onglet") { _, _ -> addTab(startUrl()) }
            .setNegativeButton("Fermer", null)
            .create()
        dialog.show()
        list.setSelection(tabs.indexOf(current).coerceAtLeast(0))
    }

    // ───────────────────────── Panneau des favoris ─────────────────────────

    private fun setupSidePanel() {
        val adapter = object : BaseAdapter() {
            override fun getCount() = favorites.size
            override fun getItem(position: Int) = favorites[position]
            override fun getItemId(position: Int) = position.toLong()
            override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
                val fav = favorites[position]
                val icon = if (fav.iconPath.isNotEmpty() && File(fav.iconPath).exists())
                    BitmapFactory.decodeFile(fav.iconPath) else null
                return listRow(iconView(icon, fav.url), fav.title, highlight = false).apply {
                    setOnClickListener {
                        current?.webView?.loadUrl(fav.url)
                        drawer.closeDrawer(GravityCompat.START)
                    }
                    setOnLongClickListener { favoriteOptions(fav); true }
                }
            }
        }
        favList.adapter = adapter

        btnAddFavorite.setOnClickListener {
            val tab = current ?: return@setOnClickListener
            if (tab.url.isEmpty()) return@setOnClickListener
            val existing = favorites.firstOrNull { it.url == tab.url }
            if (existing != null) {
                removeFavorite(existing)
            } else {
                favorites.add(Favorite(tab.title, tab.url, storage.saveIcon(tab.url, tab.favicon)))
                storage.saveFavorites(favorites)
            }
            refreshFavorites()
        }

        drawer.addDrawerListener(object : DrawerLayout.SimpleDrawerListener() {
            override fun onDrawerOpened(drawerView: View) = refreshFavorites()
        })

        findViewById<Switch>(R.id.switchAdblock).apply {
            isChecked = adBlockOn
            setOnCheckedChangeListener { _, checked ->
                storage.adBlock = checked
                adBlockOn = checked
                current?.webView?.reload()
            }
        }
        findViewById<Switch>(R.id.switchDark).apply {
            isChecked = storage.forceDark
            setOnCheckedChangeListener { _, checked ->
                storage.forceDark = checked
                tabs.forEach { applyDark(it.webView) }
                current?.webView?.reload()
            }
        }
        refreshFavorites()
    }

    private fun refreshFavorites() {
        (favList.adapter as BaseAdapter).notifyDataSetChanged()
        favEmpty.visibility = if (favorites.isEmpty()) View.VISIBLE else View.GONE
        favList.visibility = if (favorites.isEmpty()) View.GONE else View.VISIBLE

        val url = current?.url.orEmpty()
        val isFav = favorites.any { it.url == url }
        btnAddFavorite.setText(if (isFav) R.string.remove_favorite else R.string.add_favorite)
        btnAddFavorite.setCompoundDrawablesRelativeWithIntrinsicBounds(
            if (isFav) R.drawable.ic_star_filled else R.drawable.ic_star, 0, 0, 0
        )
        btnAddFavorite.alpha = if (url.isEmpty()) 0.4f else 1f
    }

    private fun favoriteOptions(fav: Favorite) {
        val index = favorites.indexOf(fav)
        AlertDialog.Builder(this)
            .setTitle(fav.title)
            .setItems(arrayOf("Ouvrir dans un nouvel onglet", "Monter", "Descendre", "Supprimer")) { _, which ->
                when (which) {
                    0 -> { addTab(fav.url); drawer.closeDrawer(GravityCompat.START) }
                    1 -> if (index > 0) { favorites.add(index - 1, favorites.removeAt(index)); storage.saveFavorites(favorites) }
                    2 -> if (index < favorites.size - 1) { favorites.add(index + 1, favorites.removeAt(index)); storage.saveFavorites(favorites) }
                    3 -> removeFavorite(fav)
                }
                refreshFavorites()
            }
            .show()
    }

    private fun removeFavorite(fav: Favorite) {
        favorites.remove(fav)
        if (fav.iconPath.isNotEmpty()) runCatching { File(fav.iconPath).delete() }
        storage.saveFavorites(favorites)
    }

    // ───────────────────────── Petits éléments d'interface ─────────────────────────

    /** Ligne de liste : icône + titre. */
    private fun listRow(icon: View, title: String, highlight: Boolean) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        minimumHeight = dp(48)
        setPadding(dp(8), dp(4), dp(4), dp(4))
        setBackgroundResource(R.drawable.item_bg)
        addView(icon, LinearLayout.LayoutParams(dp(28), dp(28)).apply { marginEnd = dp(12) })
        addView(TextView(this@MainActivity).apply {
            text = title
            maxLines = 1
            ellipsize = android.text.TextUtils.TruncateAt.END
            textSize = 15f
            setTextColor(themeColor(if (highlight) R.attr.plumeAccent else R.attr.plumeTextMain))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
    }

    /** L'icône du site, ou une pastille avec sa première lettre. */
    private fun iconView(icon: Bitmap?, url: String): View {
        if (icon != null) return ImageView(this).apply {
            setImageBitmap(icon)
            scaleType = ImageView.ScaleType.FIT_CENTER
            setPadding(dp(2), dp(2), dp(2), dp(2))
        }
        val name = Uri.parse(url).host?.removePrefix("www.") ?: "+"
        return TextView(this).apply {
            text = name.firstOrNull()?.uppercase() ?: "+"
            gravity = Gravity.CENTER
            setTextColor(Color.WHITE)
            textSize = 13f
            setBackgroundResource(R.drawable.letter_bg)
        }
    }

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun toast(text: String) = Toast.makeText(this, text, Toast.LENGTH_SHORT).show()

    // ───────────────────────── Bouton retour ─────────────────────────

    private fun setupBackButton() {
        onBackPressedDispatcher.addCallback(this) {
            val web = current?.webView
            when {
                customView != null -> exitFullscreen()
                drawer.isDrawerOpen(GravityCompat.START) -> drawer.closeDrawer(GravityCompat.START)
                address.hasFocus() -> hideKeyboard()
                web != null && web.canGoBack() -> web.goBack()
                else -> moveTaskToBack(true) // garde les onglets ouverts en arrière-plan
            }
        }
    }
}
