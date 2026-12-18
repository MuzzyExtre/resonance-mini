plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
}

android {
    namespace = "com.resonance.player"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.resonance.player"
        minSdk = 26
        targetSdk = 36
        versionCode = 2
        versionName = "1.1"
    }
    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
            // для себя, не для магазина: тот же ключ, что у отладочной, чтобы ставилась поверх неё
            signingConfig = signingConfigs.getByName("debug")
        }
    }
    buildFeatures { compose = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2026.02.01")
    implementation(composeBom)
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.material:material-icons-extended:1.7.8")
    implementation("androidx.activity:activity-compose:1.10.1")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.9.0")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.9.0")
    implementation("androidx.media3:media3-exoplayer:1.5.1")
    implementation("androidx.media3:media3-session:1.5.1")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.9.0")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")

    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}

// В Windows Gradle теряет кириллицу в путях при запуске JVM тестов.
// Переносим только локальные элементы classpath, APK остаётся в app/build.
if (System.getProperty("os.name").startsWith("Windows") && projectDir.path.any { it.code > 127 }) {
    val testCache = gradle.gradleUserHomeDir.resolve("resonance-tests/" + projectDir.path.hashCode().toUInt().toString(16))
    tasks.withType<Test>().configureEach {
        doFirst {
            val root = testCache.resolve(name)
            val paths = classpath.files.mapIndexed { index, file ->
                if (!file.exists() || file.path.all { it.code < 128 }) file
                else {
                    val target = root.resolve(index.toString())
                    if (target.exists()) target.deleteRecursively()
                    if (file.isDirectory) file.copyRecursively(target)
                    else file.copyTo(target.resolve(file.name))
                    if (file.isDirectory) target else target.resolve(file.name)
                }
            }
            classpath = project.files(paths)
        }
    }
}
