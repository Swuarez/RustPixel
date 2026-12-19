plugins {
    id("com.android.application")
}

android {
    namespace = "com.rustpixel.deck"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.rustpixel.deck"
        minSdk = 28
        targetSdk = 35
        versionCode = 600
        versionName = "0.6.0"
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
        debug {
            isDebuggable = true
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_11
        targetCompatibility = JavaVersion.VERSION_11
    }
}
