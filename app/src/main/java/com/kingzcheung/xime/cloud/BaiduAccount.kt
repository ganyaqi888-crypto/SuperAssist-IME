package com.kingzcheung.xime.cloud

import android.content.Context
import com.kingzcheung.xime.plugin.SecureValueCipher
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.json.JSONObject
import java.util.concurrent.TimeUnit

/** Device-local authorization; neither tokens nor provider choices are portable settings. */
object BaiduAccount {
    const val PREFS = "baidu_cloud_local"
    const val APP_NAME = "超级助手输入法"
    // OAuth public client identifier, not a developer secret.
    const val CLIENT_ID = "L5Jsv7AuwEydURiJE1dStxIxZZWpFjMd"
    private fun prefs(c: Context) = c.applicationContext.getSharedPreferences(PREFS, 0)
    fun configured(c: Context) = prefs(c).contains("token") && !prefs(c).getBoolean("reauth", false) &&
        (prefs(c).getLong("expires", 0) > System.currentTimeMillis() + 60_000 || prefs(c).contains("renewal_proof"))
    fun label(c: Context) = if (configured(c)) "已授权 · ${prefs(c).getString("name", "百度账号")}" else "尚未授权或授权已过期"
    fun identityCheck(c: Context): String = runCatching {
        java.security.MessageDigest.getInstance("SHA-256").digest(identity(c).toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }.take(12)
    }.getOrDefault("未登录")
    fun identity(c: Context): String = prefs(c).getString("uk", "").orEmpty().also { check(it.isNotEmpty()) { "请登录百度网盘" } }
    @Synchronized fun token(c: Context): String {
        check(configured(c)) { "百度授权已过期，请重新登录授权" }
        if (prefs(c).getLong("expires", 0) <= System.currentTimeMillis() + 5 * 60_000) {
            renewalSession(c)?.let { session ->
                try {
                    val grant = BaiduRenewalService.token(session)
                    prefs(c).edit().putString("token", SecureValueCipher.encrypt(grant.token))
                        .putLong("expires", grant.expiresAt).commit()
                } catch (e: BaiduRenewalService.ReauthorizationRequired) {
                    prefs(c).edit().putBoolean("reauth", true).commit(); throw e
                }
            }
        }
        return SecureValueCipher.decrypt(prefs(c).getString("token", "").orEmpty())?.takeIf { it.isNotBlank() }
            ?: error("百度授权无法读取，请重新登录")
    }
    internal fun client(c: Context, account: String = identity(c), guard: () -> Unit = {}): BaiduCloudClient {
        check(identity(c)==account) { "账号已变更，请重新同步" }
        return BaiduCloudClient({ synchronized(this) { check(identity(c)==account) { "账号已变更，请重新同步" };token(c) } }, APP_NAME) {
            CloudSelection.require(c, CloudProvider.BAIDU)
            check(identity(c) == account) { "账号已变更，请重新同步" }
            guard()
        }
    }
    @Synchronized fun disconnect(c: Context) {
        CloudSelection.select(c, CloudProvider.NONE)
        prefs(c).edit().clear().commit()
    }
    /** Validate identity before storing a newly granted token. Never log request URLs/errors. */
    @Synchronized fun accept(c: Context, accessToken: String, expiresSeconds: Long) {
        require(accessToken.isNotBlank() && expiresSeconds in 1..31_536_000)
        val info = accountInfo(accessToken)
        val uk = info.optString("uk")
        // A deliberate account change disables automatic upload until the user enables it again.
        com.kingzcheung.xime.settings.AutomaticSettingsBackup.setEnabled(c, false)
        c.getSharedPreferences("reply_library", 0).edit().putBoolean("sync", false).commit()
        c.getSharedPreferences("clipboard_archive", 0).edit().putBoolean("sync", false).commit()
        prefs(c).edit().remove("renewal_id").remove("renewal_proof").remove("reauth")
            .putString("token", SecureValueCipher.encrypt(accessToken))
            .putLong("expires", System.currentTimeMillis() + expiresSeconds * 1000)
            .putString("uk", uk).putString("name", info.optString("netdisk_name", "百度账号").take(100)).commit()
        com.kingzcheung.xime.learning.HabitCloud.accountChanged(c)
    }
    fun expiryLabel(c: Context): String {
        val expiry = prefs(c).getLong("expires", 0)
        val prefix = if (prefs(c).contains("renewal_proof")) "已启用自动续期 · 当前凭据至 " else "临时授权有效期至 "
        return if (expiry > 0) prefix + java.text.SimpleDateFormat("yyyy-MM-dd HH:mm", java.util.Locale.CHINA).format(java.util.Date(expiry)) else "尚无授权"
    }
    internal data class Authorization(val url: String, val state: String)
    @Synchronized internal fun prepareAuthorization(c: Context): Authorization {
        CloudSelection.require(c, CloudProvider.BAIDU)
        val session = BaiduRenewalService.newSession()
        val url = BaiduRenewalService.start(session)
        prefs(c).edit().putString("pending_id", session.id)
            .putString("pending_proof", SecureValueCipher.encrypt(session.proof)).commit()
        return Authorization(url, session.id)
    }
    @Synchronized internal fun acceptCode(c: Context, code: String, state: String) {
        CloudSelection.require(c, CloudProvider.BAIDU)
        check(state == prefs(c).getString("pending_id", null)) { "授权会话已变化，请重新登录" }
        val proof = SecureValueCipher.decrypt(prefs(c).getString("pending_proof", "").orEmpty())
            ?: error("授权会话无法读取，请重新登录")
        val grant = BaiduRenewalService.exchange(BaiduRenewalService.Session(state, proof), code, state)
        // Validate the actual Baidu identity before replacing the previous device account.
        accept(c, grant.token, ((grant.expiresAt - System.currentTimeMillis()) / 1000).coerceAtLeast(1))
        prefs(c).edit().putString("renewal_id", state)
            .putString("renewal_proof", SecureValueCipher.encrypt(proof))
            .remove("pending_id").remove("pending_proof").commit()
    }
    private fun renewalSession(c: Context): BaiduRenewalService.Session? {
        val id = prefs(c).getString("renewal_id", null) ?: return null
        val proof = SecureValueCipher.decrypt(prefs(c).getString("renewal_proof", "").orEmpty())
            ?: error("自动续期凭据无法读取，请重新授权")
        return BaiduRenewalService.Session(id, proof)
    }
    /** Read-only live check; never re-accept credentials or reset automatic sync. */
    fun testConnection(c: Context): String {
        CloudSelection.require(c, CloudProvider.BAIDU)
        val expected = identity(c)
        val info = accountInfo(token(c))
        CloudSelection.require(c, CloudProvider.BAIDU)
        check(identity(c) == expected && info.optString("uk") == expected) { "账号已变更，请重新授权" }
        return "连接成功 · " + info.optString("netdisk_name", "百度账号").take(100) + " · " +
            java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.CHINA).format(java.util.Date())
    }
    private fun accountInfo(accessToken: String): JSONObject {
        val http = OkHttpClient.Builder().connectTimeout(20, TimeUnit.SECONDS).readTimeout(30, TimeUnit.SECONDS)
            .followRedirects(false).followSslRedirects(false).build()
        val info = try {
            val url = "https://pan.baidu.com/rest/2.0/xpan/nas".toHttpUrl().newBuilder()
                .addQueryParameter("method", "uinfo").addQueryParameter("access_token", accessToken).build()
            http.newCall(Request.Builder().url(url).build()).execute().use { r ->
                check(r.isSuccessful && !r.body.source().request(65_537))
                JSONObject(r.body.string())
            }
        } catch (_: Exception) { error("无法验证百度账号，请检查网络后重新授权") }
        check(info.optInt("errno", -1) == 0) { "百度账号验证失败，请重新授权" }
        info.optString("uk").also { require(it.matches(Regex("[0-9]+"))) { "百度未返回有效账号标识" } }
        return info
    }

}
