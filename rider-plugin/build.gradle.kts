plugins {
    id("java")
    id("org.jetbrains.kotlin.jvm") version "2.4.21"
    id("org.jetbrains.intellij.platform") version "2.20.1"
}

group = "fr.hdev"
version = providers.gradleProperty("pluginVersion").get()

kotlin {
    // Rider 2026.3 tourne sur Java 25
    jvmToolchain(25)
}

repositories {
    maven("https://cache-redirector.jetbrains.com/repo1.maven.org/maven2")
    intellijPlatform {
        defaultRepositories()
    }
}

dependencies {
    intellijPlatform {
        // Rider uniquement : le plugin ne cible pas les autres IDE JetBrains
        rider(providers.gradleProperty("riderVersion")) {
            useInstaller = false
        }
    }
    testImplementation("junit:junit:4.13.2")
}

intellijPlatform {
    // Pas d'instrumentation de formulaires Swing ni d'index de recherche des réglages : build plus rapide
    instrumentCode = false
    buildSearchableOptions = false

    pluginConfiguration {
        version = providers.gradleProperty("pluginVersion")
        ideaVersion {
            sinceBuild = providers.gradleProperty("pluginSinceBuild")
            untilBuild = provider { null }
        }
    }
}
