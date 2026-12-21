package com.kingzcheung.xime.model

/** Official sherpa-onnx conversion, also recognized by the existing local archive importer. */
object EnglishSpeechModelCatalog {
    // Keep this ID aligned with NeuralEnglishSpeaker's installed model directory.
    const val KOKORO = "kokoro-multi-lang-v1_0"
    /** HuggingFace 上同一个官方转换仓库，内容与 GitHub 整包逐字节相同；整包在国内常下不动，改成逐文件下载。 */
    private const val HF_BASE = "https://huggingface.co/csukuangfj/kokoro-multi-lang-v1_0/resolve/main/"

    val models = listOf(ModelInfo(
        id = KOKORO,
        name = "自然英语朗读 · Kokoro",
        description = "英语学习栏的本地自然女声。首次下载约 334 MB，之后离线朗读；也可导入官方同名模型包。",
        category = ModelCategory.OTHER,
        versions = listOf(ModelVersion(
            version = "v1.0-20261026",
            date = "2026-10-26",
            changelog = "官方 Kokoro v1.0 ONNX 整包，固定 af_heart 美式英语声音。Kokoro 权重为 Apache-2.0；eSpeak NG 数据为 GPL-3.0。许可见「关于 → 开源许可证」。",
            size = "334 MB",
            // 文件清单既用于下载后逐个校验，也用于识别用户导入的官方整包（ModelImporter 先解包再按大小/哈希认文件）。
            files = listOf(
                ModelFile("model.onnx", HF_BASE + "model.onnx", "b40f62b166ac8164b0627ef48a0b358eda0985e272fb03ef5252e7206305da11", 325560556L),
                ModelFile("voices.bin", HF_BASE + "voices.bin", "1c5a5b983d3d50d8586d437a51f3faa2da7919ce76a013c081e65671a3447c29", 28200960L),
                ModelFile("tokens.txt", HF_BASE + "tokens.txt", "6ebb6bb288f20f3ae8d004d3c2ca27697da27c037d75e81a60e2a6a663f95425", 687L),
                ModelFile("lexicon-us-en.txt", HF_BASE + "lexicon-us-en.txt", "7daaab53a181be9885b853a8582bf1838186317e5dadacbcef9c426d6fa0da14", 5956885L),
                ModelFile("espeak-ng-data/phondata", HF_BASE + "espeak-ng-data/phondata", "4e0288957874029a8c3c9f41a8f517ad4bf18127046decbdd4b9d1d6807ce3a3", 550424L),
                ModelFile("espeak-ng-data/phonindex", HF_BASE + "espeak-ng-data/phonindex", "3ca7b8fa3b42624e4b0f152707e7a39245fce569aa99ea47c055d9e622fcf0c4", 39074L),
                ModelFile("espeak-ng-data/phontab", HF_BASE + "espeak-ng-data/phontab", "886f3fa402cb0ba73d483aa8ad000af47a6b7cc06293c75a97913fba68a530f6", 55796L),
                ModelFile("espeak-ng-data/intonations", HF_BASE + "espeak-ng-data/intonations", "3f8af65fd3eda9759a10f021d61361c120871f463515229c925995c7f90918cc", 2040L),
                ModelFile("espeak-ng-data/en_dict", HF_BASE + "espeak-ng-data/en_dict", "71bd330ba8a2e3e8076e631508208ef49449d6147c17b7bd2b4b1e1468292e35", 166944L),
                ModelFile("espeak-ng-data/lang/gmw/en", HF_BASE + "espeak-ng-data/lang/gmw/en", "4605d5330801de3641c6e366d15f129ea1f5ffbce8722642aba01ace07ab9c83", 140L),
                ModelFile("espeak-ng-data/lang/gmw/en-US", HF_BASE + "espeak-ng-data/lang/gmw/en-US", "41534c2a22df5dd4f1052ff9e1a33a3ea7bff5a26b5c02bdad5ba8ddb7524704", 257L),
                ModelFile("LICENSE", HF_BASE + "LICENSE", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30", 11358L),
            ),
        )),
    ))
}
