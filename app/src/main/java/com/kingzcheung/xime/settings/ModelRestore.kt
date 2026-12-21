package com.kingzcheung.xime.settings

import android.content.Context
import com.kingzcheung.xime.model.ModelInfo
import com.kingzcheung.xime.model.ModelManager
import com.kingzcheung.xime.model.ModelVersion
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.util.concurrent.atomic.AtomicBoolean

/** Only catalog IDs and version labels travel. URLs and paths always come from this installation. */
internal object ModelRestore {
    const val PREFS = "model_restore_plan"
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val running = AtomicBoolean()
    data class Item(val id: String, val name: String, val version: ModelVersion?, val reason: String = "")
    data class Status(val busy: Boolean = false, val message: String = "", val revision: Long = 0)
    private val progress = MutableStateFlow(Status())
    val status = progress.asStateFlow()
    private val safeId = Regex("[A-Za-z0-9][A-Za-z0-9_.+-]{0,127}")
    private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun encode(models: Map<String, String>): ByteArray {
        val root = JSONObject()
        models.toSortedMap().forEach { (id, version) ->
            if (safeId.matches(id) && version.length <= 100 && version.none { it.isISOControl() || it in "/\\:" })
                root.put(id, JSONObject().put("t", "s").put("v", version))
        }
        return root.toString().toByteArray()
    }

    fun decode(bytes: ByteArray): Map<String, String> {
        require(bytes.size <= 128 * 1024) { "模型清单过大" }
        val entries = BackupManager.parsePrefs(bytes)
        require(entries.size <= 512 && entries.all { (id, v) ->
            safeId.matches(id) && v is String && v.length <= 100 && v.none { it.isISOControl() || it in "/\\:" }
        }) { "模型清单无效" }
        return entries.mapValues { it.value as String }
    }

    fun inventory(context: Context): Map<String, String> =
        ModelManager.getDownloadedModels(context).associate { model ->
            model.id to ModelManager.installedVersionOf(context, model)?.version.orEmpty()
        }

    fun capture(context: Context): ByteArray = encode(wanted(context) + inventory(context))

    private fun wanted(context: Context) = prefs(context).all.mapNotNull { (k, v) ->
        (v as? String)?.let { k to it }
    }.toMap()

    fun adopt(context: Context, bytes: ByteArray) {
        val requested = decode(bytes)
        val missing = if (requested.isEmpty()) emptyMap() else requested - inventory(context).keys
        BackupManager.restorePrefsJson(prefs(context), encode(missing), replace = true)
        progress.value = Status(revision = progress.value.revision + 1)
    }

    fun plan(wanted: Map<String, String>, installed: Set<String>, catalog: List<ModelInfo>): List<Item> =
        wanted.toSortedMap().mapNotNull { (id, version) ->
            if (id in installed) return@mapNotNull null
            val model = catalog.find { it.id == id } ?: return@mapNotNull Item(id, id, null, "当前目录没有此模型")
            val available = model.downloadableVersions
            val exact = available.firstOrNull { it.version == version }
            val target = exact ?: available.firstOrNull()
            Item(id, model.name, target, when {
                target == null -> "已停止提供"
                exact == null && version.isNotEmpty() -> "原版本不可用，将使用当前版本"
                else -> ""
            })
        }

    fun pending(context: Context): List<Item> {
        val requested = wanted(context)
        if (requested.isEmpty()) return emptyList()
        val ready = requested.keys.filter { ModelManager.isModelDownloaded(context, it) }.toSet()
        return plan(requested, ready, ModelManager.getAllModels()).map { item ->
            val model = ModelManager.getModel(item.id)
            if (model != null && ModelManager.unknownRuntimeFiles(context, model).isNotEmpty())
                item.copy(version = null, reason = "本机有自定义文件，请在模型页确认")
            else item
        }
    }

    fun forget(context: Context, id: String) {
        prefs(context).edit().remove(id).apply()
    }

    /** An explicit restore/download tap starts one serial queue. A later restore invalidates the remaining requests. */
    fun start(context: Context) {
        if (!running.compareAndSet(false, true)) return
        val app = context.applicationContext
        val revision = progress.value.revision
        progress.value = Status(true, "正在核对本机模型…", revision)
        scope.launch {
            var message = "部分模型未完成，可稍后重试"
            try {
                val queue = pending(app).filter { it.version != null }
                for ((index, item) in queue.withIndex()) {
                    if (progress.value.revision != revision) return@launch
                    if (!prefs(app).contains(item.id)) continue
                    val info = ModelManager.getModel(item.id) ?: continue
                    progress.value = Status(true, "正在补齐 ${index + 1}/${queue.size} · ${item.name}", revision)
                    try {
                        if (!ModelManager.isModelDownloaded(app, info))
                            ModelManager.downloadModelInBackground(app, info, version = item.version).await()
                        if (progress.value.revision == revision && ModelManager.isModelDownloaded(app, info)) forget(app, item.id)
                    } catch (e: CancellationException) { currentCoroutineContext().ensureActive() }
                      catch (_: Exception) { /* Leave this ID available for a later retry. */ }
                }
                val remaining = pending(app).size
                message = if (remaining == 0) "换机所需模型已齐全" else "还有 $remaining 个模型未补齐，请检查网络或模型目录"
            } catch (_: Exception) { /* Keep the saved list even when reading local model state fails. */ }
            finally {
                if (progress.value.revision == revision) progress.value = Status(false, message, revision + 1)
                running.set(false)
            }
        }
    }
}
