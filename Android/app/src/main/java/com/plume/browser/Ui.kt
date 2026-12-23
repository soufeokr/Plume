package com.plume.browser

import android.app.Activity
import android.app.Dialog
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.RippleDrawable
import android.text.TextUtils
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.Window
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

/** Rectangle au coin inférieur droit coupé : la signature d'Opera GX, comme les tuiles de la version ordinateur. */
class CutDrawable(private val fill: Int, private val line: Int, private val cut: Float, private val lineWidth: Float) : Drawable() {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val path = Path()
    override fun onBoundsChange(b: android.graphics.Rect) {
        val i = lineWidth / 2
        path.reset()
        path.moveTo(b.left + i, b.top + i); path.lineTo(b.right - i, b.top + i); path.lineTo(b.right - i, b.bottom - i - cut)
        path.lineTo(b.right - i - cut, b.bottom - i); path.lineTo(b.left + i, b.bottom - i); path.close()
    }
    override fun draw(c: Canvas) {
        paint.style = Paint.Style.FILL; paint.color = fill; c.drawPath(path, paint)
        if (lineWidth > 0) { paint.style = Paint.Style.STROKE; paint.strokeWidth = lineWidth; paint.color = line; c.drawPath(path, paint) }
    }
    override fun setAlpha(a: Int) {}
    override fun setColorFilter(f: ColorFilter?) {}
    @Deprecated("Deprecated in Java") override fun getOpacity() = PixelFormat.TRANSLUCENT
}

/** Petits éléments d'interface communs à tous les écrans, aux couleurs du thème. */
class Ui(val activity: Activity) {
    val theme = findTheme(Storage(activity).theme)
    private val density = activity.resources.displayMetrics.density
    fun dp(v: Int) = (v * density + 0.5f).toInt()
    fun color(attr: Int): Int = TypedValue().also { activity.theme.resolveAttribute(attr, it, true) }.data

    val deep = color(R.attr.plumeBgDeep)
    val panel = color(R.attr.plumeBgPanel)
    val hover = color(R.attr.plumeBgHover)
    val input = color(R.attr.plumeBgInput)
    val border = color(R.attr.plumeBorder)
    val main = color(R.attr.plumeTextMain)
    val dim = color(R.attr.plumeTextDim)
    val accent = color(R.attr.plumeAccent)
    val head: Typeface? = activity.resources.getFont(R.font.chakra)
    /** Texte lisible sur l'accent (sombre sur Néon, Ambre…). */
    val onAccent = if ((0.2126 * Color.red(accent) + 0.7152 * Color.green(accent) + 0.0722 * Color.blue(accent)) / 255 > 0.6) 0xFF121018.toInt() else Color.WHITE

    fun ripple(content: Drawable? = null): Drawable =
        RippleDrawable(ColorStateList.valueOf((main and 0xFFFFFF) or 0x33000000), content, if (content == null) ColorDrawable(Color.WHITE) else null)

    fun cut(fill: Int = panel, line: Int = border, corner: Int = 10, width: Int = 1): Drawable = CutDrawable(fill, line, dp(corner).toFloat(), dp(width).toFloat())

    fun label(text: CharSequence, size: Float = 15f, color: Int = main, title: Boolean = false) = TextView(activity).apply {
        this.text = text; textSize = size; setTextColor(color)
        if (title) typeface = head
    }

    fun icon(res: Int, tint: Int = main, size: Int = 24) = ImageView(activity).apply {
        setImageResource(res); imageTintList = ColorStateList.valueOf(tint)
        layoutParams = LinearLayout.LayoutParams(dp(size), dp(size))
    }

    fun iconButton(res: Int, description: String, size: Int = 48, tint: Int = main, onClick: (View) -> Unit) = ImageView(activity).apply {
        setImageResource(res); imageTintList = ColorStateList.valueOf(tint); scaleType = ImageView.ScaleType.CENTER
        contentDescription = description; background = ripple(); isClickable = true; isFocusable = true
        setOnClickListener(onClick)
        layoutParams = LinearLayout.LayoutParams(dp(size), dp(48))
    }

    fun button(text: String, primary: Boolean = true, onClick: () -> Unit) = label(text, 15f, if (primary) onAccent else main, title = true).apply {
        gravity = Gravity.CENTER; setPadding(dp(18), dp(12), dp(18), dp(12))
        background = ripple(cut(if (primary) accent else hover, if (primary) accent else border, 8))
        isClickable = true; isFocusable = true; setOnClickListener { onClick() }
    }

    fun column() = LinearLayout(activity).apply { orientation = LinearLayout.VERTICAL }
    fun row() = LinearLayout(activity).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
    fun line() = View(activity).apply { setBackgroundColor(border); layoutParams = LinearLayout.LayoutParams(MATCH_PARENT, dp(1).coerceAtLeast(1)).apply { setMargins(0, dp(6), 0, dp(6)) } }

    /** Icône d'un site, ou la première lettre de son nom. */
    fun siteIcon(bitmap: Bitmap?, url: String, size: Int = 28): View {
        if (bitmap != null) return ImageView(activity).apply { setImageBitmap(bitmap); layoutParams = LinearLayout.LayoutParams(dp(size), dp(size)) }
        val letter = Privacy.hostOf(url)?.removePrefix("www.")?.firstOrNull()?.uppercase() ?: "P"
        return label(letter, size * 0.5f, onAccent, title = true).apply {
            gravity = Gravity.CENTER; background = cut(accent, accent, size / 5); layoutParams = LinearLayout.LayoutParams(dp(size), dp(size))
        }
    }

    /** Ligne : image, titre, sous-titre, et un élément à droite. */
    fun item(image: View?, title: CharSequence, subtitle: CharSequence? = null, end: View? = null, onClick: (() -> Unit)? = null) = row().apply {
        minimumHeight = dp(56); setPadding(dp(16), dp(6), dp(12), dp(6)); background = ripple()
        if (image != null) { addView(image); addView(View(activity), LinearLayout.LayoutParams(dp(16), 1)) }
        addView(column().apply {
            addView(label(title).apply { maxLines = if (subtitle == null) 2 else 1; ellipsize = TextUtils.TruncateAt.END })
            if (!subtitle.isNullOrEmpty()) addView(label(subtitle, 12.5f, dim).apply { maxLines = 3; ellipsize = TextUtils.TruncateAt.END })
        }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
        if (end != null) addView(end)
        if (onClick != null) { isClickable = true; isFocusable = true; setOnClickListener { onClick() } }
    }

    fun toggle(title: String, subtitle: String?, value: Boolean, onChange: (Boolean) -> Unit): View {
        val switch = Switch(activity).apply { isChecked = value; isClickable = false; isFocusable = false }
        return item(null, title, subtitle, switch) { switch.toggle(); onChange(switch.isChecked) }
    }

    fun section(title: String) = label(title.uppercase(), 13f, accent, title = true).apply { setPadding(dp(16), dp(20), dp(16), dp(6)); letterSpacing = 0.06f }

    /** Panneau qui monte du bas de l'écran. */
    fun sheet(title: String?, fill: LinearLayout.(close: () -> Unit) -> Unit): Dialog {
        val dialog = Dialog(activity, R.style.Theme_Plume_Sheet)
        val content = column()
        if (title != null) content.addView(label(title, 18f, main, title = true).apply { setPadding(dp(18), dp(16), dp(18), dp(8)) })
        content.fill { dialog.dismiss() }
        val scroll = ScrollView(activity).apply {
            addView(content); setBackgroundColor(panel); setPadding(0, 0, 0, dp(10)); clipToPadding = false
            foreground = object : Drawable() { // fin liseré d'accent en haut, comme les fenêtres de GX
                val p = Paint().apply { color = accent }
                override fun draw(c: Canvas) = c.drawRect(0f, scrollY.toFloat(), bounds.right.toFloat(), scrollY + dp(2).toFloat(), p)
                override fun setAlpha(a: Int) {}
                override fun setColorFilter(f: ColorFilter?) {}
                @Deprecated("Deprecated in Java") override fun getOpacity() = PixelFormat.TRANSLUCENT
            }
        }
        ViewCompat.setOnApplyWindowInsetsListener(scroll) { v, insets ->
            v.setPadding(0, 0, 0, insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.ime()).bottom + dp(10)); insets
        }
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE)
        dialog.setContentView(scroll)
        dialog.window?.apply { setLayout(MATCH_PARENT, WRAP_CONTENT); setGravity(Gravity.BOTTOM) }
        dialog.show()
        return dialog
    }

    /** Question avec un bouton d'action. */
    fun ask(title: String, message: String, action: String, onYes: () -> Unit) = sheet(title) { close ->
        addView(label(message, 15f, dim).apply { setPadding(dp(18), dp(2), dp(18), dp(16)) })
        addView(row().apply {
            setPadding(dp(18), 0, dp(18), dp(8))
            addView(button("Annuler", false) { close() }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginEnd = dp(10) })
            addView(button(action) { close(); onYes() }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
        })
    }

    /** Choix d'une valeur dans une liste. */
    fun choose(title: String, names: List<String>, selected: Int, colors: List<Int>? = null, onPick: (Int) -> Unit) = sheet(title) { close ->
        names.forEachIndexed { i, name ->
            val dot = colors?.let { View(activity).apply { background = cut(it[i], it[i], 6); layoutParams = LinearLayout.LayoutParams(dp(24), dp(24)) } }
            addView(item(dot, name, null, if (i == selected) icon(R.drawable.i_check, accent) else null) { close(); onPick(i) })
        }
    }

    /** Écran entier par-dessus le navigateur : titre, croix, contenu. */
    fun screen(title: String, content: View, actions: List<View> = emptyList(), onClose: () -> Unit) = column().apply {
        setBackgroundColor(deep); isClickable = true
        addView(row().apply {
            setBackgroundColor(panel); setPadding(dp(4), 0, dp(4), 0)
            addView(iconButton(R.drawable.i_back, "Retour") { onClose() })
            addView(label(title, 19f, main, title = true), LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
            actions.forEach(::addView)
        }, LinearLayout.LayoutParams(MATCH_PARENT, dp(56)))
        addView(content, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        layoutParams = FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT)
    }
}

fun ViewGroup.removeSelfFrom(child: View) { if (child.parent == this) removeView(child) }
fun Context.isTablet() = resources.configuration.smallestScreenWidthDp >= 600
