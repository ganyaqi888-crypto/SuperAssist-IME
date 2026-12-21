package com.kingzcheung.xime.cloud

import android.net.Uri
import android.os.Bundle
import android.webkit.WebView
import android.webkit.WebViewClient
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.widget.Toast
import android.widget.LinearLayout
import android.widget.Button
import androidx.activity.ComponentActivity
import java.util.UUID

/** Isolated official OAuth page. The main process exchanges codes with the renewal service. */
class BaiduAuthActivity : ComponentActivity() {
    companion object {
        const val TOKEN_EXTRA = "oauth_grant"
        const val EXPIRES_EXTRA = "oauth_lifetime"
        const val URL_EXTRA = "oauth_url"
        const val STATE_EXTRA = "oauth_state"
        const val CODE_EXTRA = "oauth_code"
    }
    private var state = ""
    private var consumed = false
    private lateinit var web: WebView
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        state = intent.getStringExtra(STATE_EXTRA).orEmpty()
        val authorizationUrl = intent.getStringExtra(URL_EXTRA).orEmpty()
        val parsed = Uri.parse(authorizationUrl)
        if (!state.matches(Regex("[a-f0-9]{64}")) || parsed.scheme != "https" ||
            parsed.host != "openapi.baidu.com" || parsed.path != "/oauth/2.0/authorize" ||
            parsed.userInfo != null || parsed.getQueryParameter("state") != state ||
            parsed.getQueryParameter("client_id") != BaiduAccount.CLIENT_ID ||
            parsed.getQueryParameter("response_type") != "code") { finish(); return }
        web = object : WebView(this) {
            override fun onCreateInputConnection(outAttrs: android.view.inputmethod.EditorInfo): android.view.inputmethod.InputConnection? {
                val connection = super.onCreateInputConnection(outAttrs)
                outAttrs.privateImeOptions = "superassist_sensitive_auth"
                outAttrs.imeOptions = outAttrs.imeOptions or android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
                return connection
            }
        }
        web.settings.apply {
            javaScriptEnabled = true; domStorageEnabled = true
            allowFileAccess = false; allowContentAccess = false
            mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            setSupportMultipleWindows(false)
        }
        web.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean = handle(request.url)
            @Deprecated("Legacy WebView callback")
            override fun shouldOverrideUrlLoading(view: WebView, url: String): Boolean = handle(Uri.parse(url))
            override fun onPageStarted(view: WebView, url: String, favicon: android.graphics.Bitmap?) {
                val u = Uri.parse(url)
                if (isCallback(u) && callbackCode(u) != null) { view.stopLoading(); handle(u) }
            }
            override fun onPageFinished(view: WebView, url: String) { finishOobPage() }
        }
        val layout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            fitsSystemWindows = true
            addView(Button(this@BaiduAuthActivity).apply {
                text = "授权页已显示授权码？点击完成"
                setOnClickListener {
                    (getSystemService(INPUT_METHOD_SERVICE) as android.view.inputmethod.InputMethodManager)
                        .hideSoftInputFromWindow(web.windowToken, 0)
                    web.clearFocus()
                    finishOobPage()
                }
            }, LinearLayout.LayoutParams(-1, -2))
            addView(web, LinearLayout.LayoutParams(-1, 0, 1f))
        }
        setContentView(layout)
        web.loadUrl(authorizationUrl)
    }
    private fun isCallback(u: Uri) = u.host == "openapi.baidu.com" && u.path == "/oauth/2.0/login_success" && u.scheme in setOf("http", "https") && u.userInfo == null
    private fun callbackCode(u: Uri): String? = u.getQueryParameter("code") ?:
        Uri.parse("https://callback.invalid/?" + u.encodedFragment.orEmpty()).getQueryParameter("code")
    /** Baidu OOB can display a code field instead of redirecting with a code parameter.
     * The code goes directly to our native OAuth handler and is never logged or copied. */
    private fun finishOobPage() {
        if (consumed || !::web.isInitialized) return
        val u = Uri.parse(web.url.orEmpty())
        if (u.scheme != "https" || u.host != "openapi.baidu.com" || u.userInfo != null ||
            !u.path.orEmpty().startsWith("/oauth/2.0/")) return
        web.evaluateJavascript("""(() => {
            const nodes = document.querySelectorAll('#code, .code, #authCode, input[name="code"], textarea[name="code"], #authorization_code, textarea[readonly], input[readonly]:not([type="password"]), code');
            for (const el of nodes) {
                const value = (el.value || el.textContent || '').trim();
                if (/^[A-Za-z0-9._~-]{16,1024}$/.test(value)) return value;
            }
            return '';
        })()""") { encoded ->
            if (consumed) return@evaluateJavascript
            val code = runCatching { org.json.JSONArray("[" + encoded + "]").optString(0) }.getOrDefault("")
            if (code.matches(Regex("[A-Za-z0-9._~-]{16,1024}"))) complete(code)
        }
    }
    private fun handle(u: Uri): Boolean {
        if (!isCallback(u)) return u.scheme != "https"
        if (consumed) return true
        val fields = Uri.parse("https://callback.invalid/?" + u.encodedFragment.orEmpty())
        val returnedState = fields.getQueryParameter("state") ?: u.getQueryParameter("state")
        val code = callbackCode(u)
        if (code.isNullOrBlank()) return false // OOB HTML code page: let it render, then inspect its dedicated code field.
        if (returnedState != state || code.isNullOrBlank() || code.length > 1024) {
            Toast.makeText(this, "授权未完成或校验失败，请重新登录", Toast.LENGTH_LONG).show(); finish(); return true
        }
        complete(code)
        return true
    }
    private fun complete(code: String) {
        if (consumed) return
        consumed = true
        web.loadUrl("about:blank"); web.clearHistory()
        // Account persistence belongs to the main process, avoiding stale preference caches.
        setResult(RESULT_OK, android.content.Intent()
            .putExtra(CODE_EXTRA, code).putExtra(STATE_EXTRA, state))
        finish()
    }
    override fun onDestroy() { if (::web.isInitialized) { web.stopLoading(); web.destroy() }; super.onDestroy() }
}
