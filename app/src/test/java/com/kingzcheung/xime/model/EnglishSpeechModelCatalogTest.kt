package com.kingzcheung.xime.model

import org.junit.Assert.*
import org.junit.Test
import java.io.File

class EnglishSpeechModelCatalogTest {
    @Test fun `official archive is recognized without individual loose files`() {
        val archive = File("kokoro-multi-lang-v1_0.tar.bz2")
        val match = ModelImporter.matchModels(EnglishSpeechModelCatalog.models,
            mapOf(EnglishSpeechModelCatalog.ARCHIVE_SHA256.uppercase() to archive)).single()
        assertEquals("kokoro-multi-lang-v1_0", match.model.id)
        assertEquals(archive, match.archive)
        assertTrue(match.files.isEmpty())
        assertTrue(ModelImporter.matchModels(EnglishSpeechModelCatalog.models,
            mapOf("0".repeat(64) to archive)).isEmpty())
    }

    @Test fun `natural voice installation validates its phoneme data as well as weights`() {
        val version = EnglishSpeechModelCatalog.models.single().resolvedVersion()!!
        val names = version.files.map { it.name }.toSet()
        assertTrue(names.containsAll(listOf("model.onnx", "voices.bin", "tokens.txt", "lexicon-us-en.txt",
            "espeak-ng-data/phondata", "espeak-ng-data/phonindex", "espeak-ng-data/phontab",
            "espeak-ng-data/intonations", "espeak-ng-data/en_dict", "espeak-ng-data/lang/gmw/en-US")))
        assertEquals(names.size, version.files.size)
        assertTrue(version.files.all { it.sha256.matches(Regex("[0-9a-f]{64}")) && it.sizeBytes > 0 })
    }
}
