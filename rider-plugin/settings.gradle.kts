pluginManagement {
    repositories {
        maven("https://cache-redirector.jetbrains.com/repo1.maven.org/maven2")
        maven("https://cache-redirector.jetbrains.com/plugins.gradle.org/m2")
    }
}

plugins {
    // Télécharge le JDK 25 demandé par jvmToolchain s'il n'est pas installé
    id("org.gradle.toolchains.foojay-resolver-convention") version "1.0.0"
}

rootProject.name = "hdev-designer-rider"
