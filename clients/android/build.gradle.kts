plugins {
    id("com.android.application") version "33.0.0" apply true
    id("org.jetbrains.kotlin.android") version "1.9.0" apply true
}

android {
    namespace = "com.voxclick"
    compileSdk = 33
    defaultConfig {
        applicationId = "com.voxclick"
        minSdk = 24
        targetSdk = 33
        versionCode = 1
        versionName = "1.0"
    }
    buildFeatures {
        viewBinding = true
    }
}

dependencies {
    implementation("androidx.core:core-ktx:1.13.0")
    implementation("androidx.lifecycle:lifecycle-runtime-ktx:2.8.0")
    implementation("androidx.annotation:annotation:1.6.0")
}
