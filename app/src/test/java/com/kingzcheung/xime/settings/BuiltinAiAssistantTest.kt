package com.kingzcheung.xime.settings

import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.util.zip.ZipFile

class BuiltinAiAssistantTest {
    @Test fun freshAndOlderInstallsUpdateButNewerAndSameStayUntouched() {
        assertTrue(BuiltinAiAssistant.shouldInstall(null))
        assertTrue(BuiltinAiAssistant.shouldInstall("0.1.4"))
        assertFalse(BuiltinAiAssistant.shouldInstall(BuiltinAiAssistant.VERSION))
        assertFalse(BuiltinAiAssistant.shouldInstall("0.2.0"))
        assertFalse(BuiltinAiAssistant.shouldInstall("custom-local"))
    }

    @Test fun bundledArchiveContainsCodeOnlyAndMatchesInstallerIdentity() {
        ZipFile(File("build/generated/superassist-assets/${BuiltinAiAssistant.ASSET}")).use { zip ->
            assertEquals(setOf("LICENSE", "README.txt", "manifest.yaml", "main.lua", "libs/api.lua",
                "libs/calc.lua", "libs/skills.lua", "libs/response.lua"), zip.entries().asSequence().filterNot { it.isDirectory }.map { it.name }.toSet())
            val manifest = zip.getInputStream(zip.getEntry("manifest.yaml")).bufferedReader().use { it.readText() }
            assertTrue(manifest.contains("id: ${BuiltinAiAssistant.ID}"))
            assertTrue(manifest.contains("version: ${BuiltinAiAssistant.VERSION}"))
        }
    }
}
