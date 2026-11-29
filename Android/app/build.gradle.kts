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
    }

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
}

dependencies {
    implementation("androidx.core:core-ktx:1.15.0")
    implementation("androidx.activity:activity-ktx:1.9.3")
    implementation("androidx.drawerlayout:drawerlayout:1.2.0")
    implementation("androidx.webkit:webkit:1.12.1")
}
