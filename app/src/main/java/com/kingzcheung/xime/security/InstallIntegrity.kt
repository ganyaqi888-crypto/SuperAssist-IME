package com.kingzcheung.xime.security

import android.content.Context
import android.content.pm.PackageManager
import com.kingzcheung.xime.BuildConfig
import java.security.MessageDigest

/**
 * 超级助手输入法独立发行的签名提示，基于上游自检实现。
 *
 * 系统装 APK 时已经核对过每个文件都没被动过，改了内容就必须重新签名；别人没有作者的签名密钥，
 * 只能换成自己的。所以这里只看装着的这个包是谁签的：不是作者那把就提示。
 *
 * 防得住：拆包改代码、加广告或偷字后重新签名再发的包，以及别人用源码自己编了换签名的包。
 * 防不住：改包的人同时把这段检查删掉；系统本身被改（root、改过的系统）。所以还要靠只从官方下载页下载。
 *
 * 代价：进程启动后在后台读一次签名、算一次 SHA-256（约 1 KB 证书），不到 5 ms，结果缓存，打字时不经过。
 * 没有开关，不进 perf_costs.json 那张按开关登记的表。
 */
object InstallIntegrity {

    /**
 * 本独立项目的公开签名证书摘要。发布签名及 Android 签名轮换谱系单独备份，私钥不进入源码。
 * OFFICIAL 在本类中仅表示本项目认可的发行签名，不表示获得 CyIME 上游背书。
     */
    internal val OFFICIAL_CERTS: Set<String> = setOf(
        // SuperAssist IME independent release certificate; not Cyletix's signing identity.
        "96faa51ab7d40898cfe73bbf0640b3525f67b1e136ac12890d79a8d14d6583f0",
    )

    const val DOWNLOAD_URL = "https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases"

    enum class Result {
        /** 作者签名。 */
        OFFICIAL,
        /** 别的签名：提示用户。 */
        FOREIGN,
        /** 个别系统读不出签名：不提示，宁可漏报也不误报。 */
        UNKNOWN,
        /** debug 包不检查：贡献者自己编的调试包本来就是自己的签名。 */
        SKIPPED,
    }

    @Volatile
    private var cached: Result? = null

    /** 第一次调用要读包信息，放后台线程；之后直接返回缓存。 */
    fun check(context: Context): Result {
        cached?.let { return it }
        val result = if (BuildConfig.DEBUG) Result.SKIPPED else readSigners(context).let { signers ->
            if (signers == null) Result.UNKNOWN else classify(signers.first, signers.second)
        }
        cached = result
        return result
    }

    /**
     * [current] 是现在给包签名的证书；[history] 是单签名时系统记下的轮换历史（含现在这把）。
     * 多签名时每一把都要是作者的；单签名时现在这把或它轮换前的任一把是作者的就算官方。
     */
    internal fun classify(current: List<String>, history: List<String>): Result {
        if (current.isEmpty()) return Result.UNKNOWN
        if (current.all { it.lowercase() in OFFICIAL_CERTS }) return Result.OFFICIAL
        if (current.size == 1 && history.any { it.lowercase() in OFFICIAL_CERTS }) return Result.OFFICIAL
        return Result.FOREIGN
    }

    private fun readSigners(context: Context): Pair<List<String>, List<String>>? = runCatching {
        val info = context.packageManager.getPackageInfo(context.packageName, PackageManager.GET_SIGNING_CERTIFICATES)
        val signing = info.signingInfo ?: return null
        val current = signing.apkContentsSigners.orEmpty().map { sha256(it.toByteArray()) }
        val history = if (signing.hasMultipleSigners()) emptyList()
        else signing.signingCertificateHistory.orEmpty().map { sha256(it.toByteArray()) }
        current to history
    }.getOrNull()

    private fun sha256(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
}
