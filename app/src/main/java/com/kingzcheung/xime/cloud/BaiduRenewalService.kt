package com.kingzcheung.xime.cloud

import android.os.Looper
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.security.SecureRandom
import java.util.concurrent.TimeUnit

/** OAuth-only broker. Never receives keyboard text or library files. Call on IO threads. */
internal object BaiduRenewalService {
    private const val ORIGIN = "https://superassist-baidu-auth.ganyaqi888.workers.dev"
    private val http = OkHttpClient.Builder().connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(25, TimeUnit.SECONDS).callTimeout(30, TimeUnit.SECONDS)
        .followRedirects(false).followSslRedirects(false).retryOnConnectionFailure(false).build()
    data class Session(val id: String, val proof: String)
    data class Grant(val token: String, val expiresAt: Long)
    class ReauthorizationRequired : Exception("百度授权已撤销或失效，请重新授权")
    fun newSession(): Session {
        fun random() = ByteArray(32).also { SecureRandom().nextBytes(it) }
            .joinToString("") { "%02x".format(it.toInt() and 255) }
        return Session(random(), random())
    }
    fun start(session: Session): String {
        val url = request(session, "start").getString("authorization_url")
        val parsed = android.net.Uri.parse(url)
        check(parsed.scheme == "https" && parsed.host == "openapi.baidu.com" &&
            parsed.path == "/oauth/2.0/authorize" && parsed.userInfo == null &&
            parsed.getQueryParameter("state") == session.id &&
            parsed.getQueryParameter("client_id") == BaiduAccount.CLIENT_ID &&
            parsed.getQueryParameter("response_type") == "code") { "授权地址校验失败" }
        return url
    }
    fun exchange(session: Session, code: String, state: String): Grant {
        require(state == session.id && code.length in 1..1024)
        return grant(request(session, "exchange", JSONObject().put("code", code).put("state", state)))
    }
    fun token(session: Session): Grant = grant(request(session, "token"))
    fun revoke(session: Session) { request(session, "revoke") }
    private fun grant(json: JSONObject): Grant {
        val token = json.getString("access_token")
        val expiry = json.getLong("expires_at")
        check(token.isNotBlank() && token.length <= 8192 && expiry > System.currentTimeMillis() &&
            expiry <= System.currentTimeMillis() + 31_536_000_000L && json.optBoolean("renewable"))
        return Grant(token, expiry)
    }
    private fun request(session: Session, action: String, body: JSONObject = JSONObject()): JSONObject {
        check(Looper.myLooper() != Looper.getMainLooper()) { "授权网络操作不能在输入线程运行" }
        require(session.id.matches(Regex("[a-f0-9]{64}")) && session.proof.matches(Regex("[a-f0-9]{64}")))
        val request = Request.Builder().url("$ORIGIN/v1/sessions/${session.id}/$action")
            .header("Authorization", "Bearer ${session.proof}").header("User-Agent", "SuperAssist/1.0")
            .post(body.toString().toRequestBody("application/json".toMediaType())).build()
        try {
            return SyncCancellation.execute(http.newCall(request)).use { response ->
                if (response.code == 401) throw ReauthorizationRequired()
                check(response.isSuccessful && !response.body.source().request(65_537))
                JSONObject(response.body.string())
            }
        } catch (e: ReauthorizationRequired) { throw e }
        catch (_: Exception) { error("无法连接百度授权服务，请检查网络；本地输入不受影响") }
    }
}
