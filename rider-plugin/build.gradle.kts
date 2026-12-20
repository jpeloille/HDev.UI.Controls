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
    testImplementation("com.google.code.gson:gson:2.11.0")
}

tasks.test {
    // Test de bout en bout avec le vrai hôte s'il est construit (dotnet build HDev.UI.Designer.Host)
    val host = rootDir.resolve("../HDev.UI.Designer.Host/bin/Debug/net10.0/hdev-designer.dll")
    if (host.isFile) systemProperty("hdev.host.dll", host.canonicalPath)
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

// Essai manuel : ./gradlew runIde -PrunIdeProject=/chemin/du/projet
tasks.runIde {
    providers.gradleProperty("runIdeProject").orNull?.let { args(it) }
    System.getenv("DISPLAY")?.let { environment("DISPLAY", it) }
    jvmArgs("-Djava.awt.headless=false", "-Didea.trust.all.projects=true", "-Djb.consents.confirmation.enabled=false", "-Djb.privacy.policy.text=<!--999.999-->")
}
