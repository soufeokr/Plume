plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "com.plume.browser"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.plume.browser"
        minSdk = 26
        targetSdk = 35
        // Fournis par la compilation automatique sur GitHub (numéro du build et tag de version)
        versionCode = System.getenv("PLUME_VERSION_CODE")?.toIntOrNull() ?: 1
        versionName = System.getenv("PLUME_VERSION_NAME") ?: "1.0"
        // Où l'appli cherche ses mises à jour ; le banc de test y met un faux serveur
        buildConfigField("String", "RELEASES", "\"" + (System.getenv("PLUME_RELEASES_URL") ?: "https://api.github.com/repos/soufeokr/Plume/releases?per_page=20") + "\"")
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    buildFeatures { buildConfig = true }

    // Clé de signature des versions publiées. Elle n'est jamais dans le dépôt : sur GitHub,
    // elle vient des secrets du dépôt. Sans elle, on signe avec la clé de debug comme avant.
    val releaseKeystore = System.getenv("PLUME_KEYSTORE_FILE")?.let { file(it) }?.takeIf { it.exists() }
    signingConfigs {
        if (releaseKeystore != null) {
            create("release") {
                storeFile = releaseKeystore
                storeType = "pkcs12"
                storePassword = System.getenv("PLUME_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("PLUME_KEY_ALIAS") ?: "plume"
                keyPassword = System.getenv("PLUME_KEYSTORE_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            // Réduit fortement la taille de l'APK
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
    sourceSets["main"].assets.srcDir(layout.buildDirectory.dir("partage"))
}

// Script contre les pubs YouTube : le même fichier que la version ordinateur
val partage by tasks.registering(Copy::class) {
    from("../../Windows/youtube-adblock.js")
    into(layout.buildDirectory.dir("partage"))
}
tasks.named("preBuild") { dependsOn(partage) }

dependencies {
    implementation("androidx.core:core-ktx:1.15.0")
    implementation("androidx.activity:activity-ktx:1.9.3")
    implementation("androidx.webkit:webkit:1.12.1")

    testImplementation("junit:junit:4.13.2")
    androidTestImplementation("androidx.test:runner:1.6.2")
    androidTestImplementation("androidx.test:core:1.6.1")
    androidTestImplementation("androidx.test.ext:junit:1.2.1")
}
