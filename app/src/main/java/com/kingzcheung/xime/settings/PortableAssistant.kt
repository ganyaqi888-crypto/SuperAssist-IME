package com.kingzcheung.xime.settings

import android.content.Context
import com.kingzcheung.xime.plugin.SecureValueCipher
import com.kingzcheung.xime.plugin.ValueCipher
import org.json.JSONObject

/** Transfer settings by name; Credentials are allowed only within an authenticated private profile. */
internal object PortableAssistant {
    const val ENTRY = "assistant_options_v1"
    const val STORE = "plugin_cfg_${BuiltinAiAssistant.ID}"
    private val options = setOf("model", "thinkingMode", "thinkingProtocol", "reasoningEffort", "maxTokens",
        "tokenField", "timeoutSeconds", "historyTurns")
    private val connection = setOf("baseUrl", "apiKey")
    private val custom = setOf("systemPrompt", "skills_v1")
    private val behavior = Regex("skill(?:Mode|Memory)_[a-zA-Z0-9_-]{1,64}")
    fun allowed(key: String, includePrompts: Boolean, privateProfile: Boolean = false) =
        (privateProfile && key in connection) ||
        key in options || behavior.matches(key) || (includePrompts && key in custom)

    fun connectionStatus(context: Context): String {
        val prefs = context.getSharedPreferences(STORE, 0)
        return "本机 AI · " + listOf("baseUrl" to "接口", "apiKey" to "密钥", "model" to "模型").joinToString(" · ") { (key, name) ->
            val stored = prefs.getString(key, null)
            name + when {
                stored == null -> "未填"
                else -> when (val item = runCatching { SecureValueCipher.read(stored) }.getOrNull()) {
                    is ValueCipher.Read.Value -> if (item.text.isBlank()) "未填" else "已存"
                    else -> "待解锁"
                }
            }
        }
    }

    fun export(context: Context, includePrompts: Boolean, cipher: ValueCipher = SecureValueCipher, privateProfile: Boolean = false): ByteArray {
        val prefs = context.getSharedPreferences(STORE, Context.MODE_PRIVATE)
        val result = JSONObject().put("_prompts", JSONObject().put("t", "b").put("v", includePrompts))
        for ((key, stored) in prefs.all) {
            if (!allowed(key, includePrompts, privateProfile)) continue
            require(stored is String) { "AI 助手配置类型无效" }
            val value = (cipher.read(stored) as? ValueCipher.Read.Value)?.text
                ?: error("AI 助手设置暂时不可读取，请解锁后重试")
            result.put(key, JSONObject().put("t", "s").put("v", value))
        }
        return result.toString().toByteArray()
    }

    fun applyOptions(context: Context, json: ByteArray, cipher: ValueCipher = SecureValueCipher, privateProfile: Boolean = false) {
        val data = BackupManager.parsePrefs(json)
        val prompts = data["_prompts"] == true
        val prefs = context.getSharedPreferences(STORE, Context.MODE_PRIVATE)
        val editor = prefs.edit()
        prefs.all.keys.filter { allowed(it, prompts, privateProfile) }.forEach { editor.remove(it) }
        for ((key, value) in data) {
            if (key == "_prompts") continue
            require(allowed(key, prompts, privateProfile) && value is String && value.length <= 512 * 1024) { "AI 助手设置无效" }
            editor.putString(key, cipher.encrypt(value))
        }
        check(editor.commit()) { "无法保存 AI 助手设置" }
        if (privateProfile) {
            for (key in connection + "model") {
                val stored = prefs.getString(key, null)
                val restored = stored?.let { (cipher.read(it) as? ValueCipher.Read.Value)?.text ?: error("AI 配置回读失败") }
                check(restored == data[key]) { "AI 连接校验失败，正在撤销" }
            }
        }
    }
}
