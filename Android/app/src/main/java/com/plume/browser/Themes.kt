package com.plume.browser

/** Un thème de Plume : mêmes couleurs que sur Windows (Windows/Theme.cs). */
data class PlumeTheme(
    val key: String, val name: String, val style: Int, val isLight: Boolean,
    val bgDeep: String, val bgInput: String, val border: String,
    val textMain: String, val textDim: String, val accent: String,
)

val THEMES = listOf(
    PlumeTheme("rubis", "Rubis", R.style.Theme_Plume, false, "#0E0C15", "#0A0910", "#2A2537", "#EDEAF5", "#8D869E", "#FA1E4E"),
    PlumeTheme("amethyste", "Améthyste", R.style.Theme_Plume_Amethyste, false, "#0F0B18", "#0A0712", "#31264A", "#EEE9FA", "#9187AB", "#A970FF"),
    PlumeTheme("neon", "Néon", R.style.Theme_Plume_Neon, false, "#070D0A", "#050A07", "#1E3328", "#E4F5EC", "#7E9C8C", "#1EF28F"),
    PlumeTheme("lagon", "Lagon", R.style.Theme_Plume_Lagon, false, "#061116", "#040C10", "#1A3742", "#E3F3F8", "#7B9BA6", "#00D2FF"),
    PlumeTheme("ambre", "Ambre", R.style.Theme_Plume_Ambre, false, "#110D07", "#0B0804", "#3A2D1A", "#F7EFE2", "#A6977F", "#FFAA1F"),
    PlumeTheme("sakura", "Sakura", R.style.Theme_Plume_Sakura, false, "#130A10", "#0C060A", "#3B2233", "#F8E9F2", "#A88B9C", "#FF5FA8"),
    PlumeTheme("glacier", "Glacier", R.style.Theme_Plume_Glacier, false, "#0A0F16", "#070B10", "#24344A", "#E6EEF8", "#8494A8", "#6DB6FF"),
    PlumeTheme("nacre", "Nacre", R.style.Theme_Plume_Nacre, true, "#E9E6EF", "#FFFFFF", "#D2CCDD", "#1B1726", "#6B6580", "#E0144A"),
)

fun findTheme(key: String) = THEMES.firstOrNull { it.key == key } ?: THEMES[0]

/** Fonds de la page d'accueil, repris de la version ordinateur. */
val WALLPAPERS = listOf("aurore" to "Aurore", "nebuleuse" to "Nébuleuse", "synthwave" to "Synthwave", "uni" to "Uni")
