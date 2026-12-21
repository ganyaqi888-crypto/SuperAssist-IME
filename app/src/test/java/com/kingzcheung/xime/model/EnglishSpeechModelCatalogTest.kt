package com.kingzcheung.xime.model

import org.junit.Assert.*
import org.junit.Test
import java.io.File

class EnglishSpeechModelCatalogTest {
    /** 官方整包（GitHub 的 .tar.bz2）仍可用：导入时 ModelImporter 先解包，再按成员文件的大小和哈希认出这套模型。 */
    @Test fun `official archive is recognized by its member files`() {
        val loose = EnglishSpeechModelCatalog.models.single().resolvedVersion()!!.files
            .associate { it.sha256.uppercase() to File(it.name) }
        val match = ModelImporter.matchModels(EnglishSpeechModelCatalog.models, loose).single()
        assertEquals("kokoro-multi-lang-v1_0", match.model.id)
        assertNull(match.archive)
        assertEquals(loose.size, match.files.size)
        assertTrue(ModelImporter.matchModels(EnglishSpeechModelCatalog.models,
            mapOf("0".repeat(64) to File("kokoro-multi-lang-v1_0.tar.bz2"))).isEmpty())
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
