package com.kingzcheung.xime.settings

import android.content.Context
import android.util.AtomicFile
import com.kingzcheung.xime.cloud.CloudBackups
import com.kingzcheung.xime.settings.SettingsMerge.encode
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONObject
import java.io.File
import java.util.UUID

internal object SettingsSync {
    enum class Role { OFF, HOST, FOLLOW, OFFER }
    data class Review(val id: String, val name: String, val request: SettingsMerge.Pending,
                      val previous: SettingsMap, val newer: Boolean)
    data class State(val role: Role = Role.OFF, val host: String = "", val busy: Boolean = false,
                     val message: String = "", val version: Long = 0, val pending: Int = 0,
                     val kept: Int = 0, val reviews: List<Review> = emptyList(), val last: Long = 0)
    private val status = MutableStateFlow(State())
    val state = status.asStateFlow()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val mutex = Mutex()
    private const val MASTER = "master.bin"
    private const val PREF = "sync_membership_v1"
    private val filename = Regex("change-[0-9a-f-]{36}\\.bin")
    private var app: Context? = null
    private fun prefs(c: Context) = c.getSharedPreferences(PREF,0)
    private fun role(c: Context) = Role.valueOf(prefs(c).getString("role", "OFF")!!)
    private fun id(c: Context): String = prefs(c).getString("id",null) ?: UUID.randomUUID().toString().also {
        check(prefs(c).edit().putString("id",it).commit())
    }
    private val edits = SettingsBackupDebouncer(scope, 6000L) { app?.let { sync(it) } }
    private val idle = SyncIdleGate { android.os.SystemClock.elapsedRealtime() }
    private val resume = SettingsBackupDebouncer(scope, SyncIdleGate.QUIET + 200) { app?.let { sync(it) } }
    fun keyboard(viewOpen: Boolean? = null, shown: Boolean? = null) {
        if (idle.note(viewOpen, shown)) resume.signal()
        else if (viewOpen == true || shown == true) resume.cancelWaiting()
    }
    private fun requireIdle() {
        if (!idle.defer()) return
        if (idle.hidden()) resume.signal()
        throw Notice("键盘使用中，收起后再同步。手动操作请稍后重试")
    }

    @Synchronized fun init(c: Context) {
        if (app != null) return
        app = c.applicationContext
        status.value = State(role(c))
        if (role(c) != Role.OFF) {
            SettingsSyncJob.schedule(c)
            edits.signal()
        }
    }
    fun changed(c: Context) {
        if (status.value.role == Role.OFF) return
        edits.signal()
        SettingsSyncJob.schedule(c, change = true)
    }
    fun poll(c: Context) {
        if (status.value.role != Role.OFF && !mutex.isLocked) scope.launch { sync(c.applicationContext) }
    }
    fun select(c: Context, mode: Role, reset: Boolean = false) {
        scope.launch { sync(c.applicationContext, mode, reset) }
    }
    fun decide(c: Context, review: Review, accept: Boolean) {
        scope.launch { sync(c.applicationContext, decision = review to accept) }
    }
    private class Notice(val safe: String): Exception()
    private fun insist(ok: Boolean, hint: String) { if (!ok) throw Notice(hint) }
    private fun disk(c: Context) = AtomicFile(File(c.noBackupFilesDir,"member-settings-v1.bin"))
    private fun read(c: Context): JSONObject =
        JSONObject(ProfileVault.open(disk(c).readFully(),ProfileVault.local(c),local=true).decodeToString())
    private fun save(c: Context, packet: JSONObject) {
        val bytes = ProfileVault.seal(packet.toString().toByteArray(), ProfileVault.local(c), local=true)
        val file = disk(c)
        val out = file.startWrite()
        try { out.write(bytes); file.finishWrite(out) } catch (e: Exception) { file.failWrite(out); throw e }
    }
    private fun key(c: Context) = java.security.MessageDigest.getInstance("SHA-256")
        .digest(CloudBackups.destination(c).toByteArray()).joinToString("") { "%02x".format(it) }
    private fun membership(c: Context, mode: Role, owner: String, version: Long) {
        val edit = prefs(c).edit().putString("role",mode.name).putString("host",owner).putLong("revision",version)
        if (mode != Role.OFF) edit.putString("account", key(c))
        check(edit.commit())
        if (mode == Role.OFF) {
            SettingsSyncJob.stop(c)
            disk(c).delete()
        } else SettingsSyncJob.schedule(c)
    }
    private fun master(c: Context, version: Long, data: SettingsMap, decisions: JSONObject) =
        JSONObject().put("host",id(c)).put("name",PersonalSettingsBackup.deviceName(c))
            .put("revision",version).put("values",SettingsMerge.json(data)).put("decisions",decisions)

    suspend fun sync(c: Context, mode: Role? = null, reset: Boolean = false,
                     decision: Pair<Review,Boolean>? = null): Boolean = mutex.withLock {
        val was = role(c)
        val target = mode ?: was
        if (was == Role.OFF && target == Role.OFF) return@withLock false
        status.value = status.value.copy(busy=true)
        var channel: SettingsChannel? = null
        try {
            if (target == Role.OFF && was != Role.HOST) {
                // Local opt-out never requires a working network.
                membership(c,Role.OFF,"",0)
                status.value = State(message = "已独立使用，不再接收或上传")
                return@withLock false
            }
            if (was == Role.FOLLOW && target == Role.OFFER) {
                check(prefs(c).edit().putString("role",Role.OFFER.name).commit())
                status.value = status.value.copy(role=Role.OFFER, message="已停止接收主机设置")
                return@withLock false
            }
            if (target == Role.FOLLOW && mode == null) requireIdle()
            insist(CloudBackups.configured(c), "请先连接同一个网盘")
            if (was != Role.OFF) insist(prefs(c).getString("account",null) == key(c), "网盘已更换，已暂停。请切回原账号")
            insist(ProfileVault.enabled(c), "请先在换机页启用加密换机，成员请先恢复同一份加密备份")
            val remote = SettingsChannel(c).also { channel = it }
            val names = remote.list()
            val mine = id(c)
            val root = if (MASTER in names) remote.get(MASTER) else null
            val owner = root?.getString("host").orEmpty()
            val revision = root?.getLong("revision") ?: 0L
            val released = root?.optBoolean("released") == true
            if (was != Role.OFF) {
                insist(root != null && owner == prefs(c).getString("host",null) && !released,
                    "原主机已退出或更换。请先独立使用，再重新加入")
                insist(revision >= prefs(c).getLong("revision",0), "检测到网盘旧版本，已暂停应用")
            }
            if (target == Role.OFF) {
                insist(owner == mine, "当前设备不是主机")
                remote.put(MASTER, JSONObject().put("host",mine).put("released",true).put("revision",revision+1))
                membership(c,Role.OFF,"",0)
                status.value = State(message="已释放主机，其他设备可以接任")
                SettingsSyncJob.notify(c, emptyList())
                return@withLock false
            }
            val result = if (target == Role.HOST) {
                insist(was == Role.OFF || was == Role.HOST, "请先退出成员模式")
                insist(root == null || released || owner == mine, "已有主机，请先在原主机释放")
                val existing = root?.takeUnless { released }
                host(c,remote,names,existing,revision,decision)
            } else {
                insist(root != null && !released && owner != mine, "请先在另一台手机设立主机")
                member(c,remote,requireNotNull(root),target,was,reset)
            }
            membership(c,target,if(target == Role.HOST) mine else owner,result.version)
            status.value = result.copy(last=System.currentTimeMillis())
            SettingsSyncJob.notify(c,result.reviews)
            false
        } catch (e: CancellationException) { throw e }
          catch (e: Exception) {
            val msg = when (e) {
                is Notice -> e.safe
                is ProfileVault.CodeNeeded -> "配对密钥不一致，请先恢复主机的加密换机备份"
                else -> (channel?.stage ?: "准备同步") + "未完成，请检查网盘和网络后重试"
            }
            status.value = status.value.copy(message=msg)
            e !is Notice
        } finally { status.value = status.value.copy(busy=false) }
    }

    private suspend fun host(c: Context, remote: SettingsChannel, names: Set<String>, root: JSONObject?,
                             revision: Long, decision: Pair<Review, Boolean>?): State {
        val acks = root?.getJSONObject("decisions") ?: JSONObject()
        val name = PersonalSettingsBackup.deviceName(c)
        val current = SharedSettings.capture(c)
        val reviews = mutableListOf<Review>()
        val last = root?.let { SettingsMerge.map(it.getJSONObject("values")) }
        var publish = current != last || name != root?.optString("name")
        val latest = revision + if (publish) 1 else 0
        for (file in names.filter { filename.matches(it) }) {
            val slug = file.removePrefix("change-").removeSuffix(".bin")
            if (slug == id(c) || root == null) continue
            val packet = remote.get(file)
            if (packet.getString("owner") != id(c) || !packet.has("change")) continue
            val request = SyncApplyPolicy.shared(SettingsMerge.decode(packet.getJSONObject("change")))
            if (request.changes.isEmpty()) continue
            if (acks.optString(slug).endsWith(request.token)) continue
            SharedSettings.validate(request.changes)
            val old = request.changes.keys.associateWith { current[it].orEmpty() }
            reviews += Review(slug, packet.getString("name").take(40),request,old,request.baseVersion < latest)
        }
        var data = current
        var message = if (publish) "已发布主机设置" else "主机设置已同步"
        if (decision != null) {
            val (shown, accept) = decision
            val item = reviews.find { it.id == shown.id }
            insist(item != null && item.request == shown.request && (!accept || item.previous == shown.previous),
                "设置或提议已改变，请刷新后重新确认")
            val request = shown.request
            if (accept) {
                data = SettingsMerge.apply(current, request.changes)
                applyChecked(c,remote,current,data)
            }
            acks.put(shown.id,(if(accept) "yes:" else "no:") + request.token)
            publish = true
            reviews.remove(item)
            message = if (accept) "已采纳并发布给跟随设备" else "已拒绝，成员保留本机值"
        }
        val next = if (publish) revision+1 else revision
        if (publish) remote.put(MASTER, master(c,next,data,acks), createOnly = MASTER !in names)
        android.util.Log.i("CySync", "host published=" + publish + " awaiting=" + reviews.size)
        return State(Role.HOST, name, message=message,version=next,reviews=reviews)
    }

    private suspend fun applyChecked(c: Context, remote: SettingsChannel, before: SettingsMap, after: SettingsMap) {
        if (before == after) return
        PersonalSettingsBackup.withSnapshotLock {
            check(CloudBackups.destination(c) == remote.destination)
            insist(SharedSettings.capture(c) == before, "本机刚有新改动，稍后会重新合并")
            saveLocalUndo(c,before)
            requireIdle()
            SharedSettings.update(c,before,after)
        }
    }
    private fun saveLocalUndo(c: Context, before: SettingsMap) {
        val file = AtomicFile(File(c.noBackupFilesDir,"sync-before-apply.bin"))
        val bytes = ProfileVault.seal(SettingsMerge.json(before).toString().toByteArray(), ProfileVault.local(c), true)
        val out = file.startWrite()
        try { out.write(bytes); file.finishWrite(out) } catch (e:Exception) { file.failWrite(out);throw e }
    }

    private suspend fun member(c:Context, remote: SettingsChannel, root:JSONObject, target:Role, was:Role, reset:Boolean):State {
        val version = root.getLong("revision")
        val host = SyncApplyPolicy.shared(SettingsMerge.map(root.getJSONObject("values")))
        SharedSettings.validate(host)
        val owner = root.getString("host")
        val first = was == Role.OFF
        val snapshot = if (first) JSONObject() else read(c)
        val original = snapshot.optJSONObject("sent")?.let(SettingsMerge::decode)
        val sent = original?.let { SyncApplyPolicy.shared(it) }
        val previous = snapshot.optJSONObject("local")?.let(SettingsMerge::map)?.let { SyncApplyPolicy.shared(it) }
        val exceptions = snapshot.optJSONObject("kept")?.let(SettingsMerge::map)?.let { SyncApplyPolicy.shared(it) }?.keys.orEmpty()
        val ack = root.getJSONObject("decisions").optString(id(c))
        val local = SharedSettings.capture(c)
        val plan = SettingsMerge.reconcile(previous ?: local,local,sent,host,version,ack,exceptions,
            target == Role.FOLLOW, reset)
        val request = plan.request
        val same = snapshot.optLong("revision",-1) == version && was == target
        val priorFiles = snapshot.optJSONObject("hostFiles")?.let(SettingsMerge::map)?.let { SyncApplyPolicy.shared(it) }.orEmpty()
        val versions = if (same && !reset && priorFiles.isNotEmpty())
            priorFiles else SyncApplyPolicy.fileVersions(host)
        val desired = SyncApplyPolicy.desired(local, plan.desired, previous, priorFiles, versions,
            same, reset || was != target)
        val changed = SettingsMerge.diff(local,desired)
        val ignored = plan.desired.keys.filter { it.startsWith("file/") && it !in changed && plan.desired[it] != local[it] }
        val applied = changed.keys.filter { it.startsWith("file/") && !changed[it].isNullOrEmpty() }
        android.util.Log.i("CySync", "member same=" + same + " pending=" + (request != null) +
            " skip=" + ignored.map(SyncApplyPolicy::kind).distinct() +
            " write=" + applied.map(SyncApplyPolicy::kind).distinct())
        if (changed.isNotEmpty()) requireIdle()
        val file = "change-" + id(c) + ".bin"
        if (request != original || first && file in remote.list()) {
            val packet = JSONObject().put("name",PersonalSettingsBackup.deviceName(c)).put("owner",owner)
            if (request != null) packet.put("change",request.encode())
            remote.put(file,packet)
            // Save the outbound token if an editor opens while the upload is in progress.
            // Keep the old revision so the incoming update will still be applied after idle.
            if (changed.isNotEmpty() && !first && request != null && request != sent) {
                val staged = JSONObject(snapshot.toString()).put("sent",request.encode())
                    .put("local",SettingsMerge.json(local))
                    .put("kept", SettingsMerge.json(plan.kept.associateWith { "1" }))
                    .put("hostFiles", SettingsMerge.json(priorFiles - plan.kept - request.changes.keys))
                save(c, staged)
            }
        }
        applyChecked(c,remote,local,desired)
        // Actual device defaults and retained local assets are not edits made by the user.
        val actual = if (changed.isEmpty()) local else {
            val captured = SharedSettings.capture(c)
            SettingsMerge.apply(local, changed.keys.associateWith { captured[it].orEmpty() })
        }
        val next = JSONObject().put("revision",version).put("local",SettingsMerge.json(actual))
            .put("hostFiles",SettingsMerge.json(versions - plan.kept - request?.changes.orEmpty().keys))
            .put("kept",SettingsMerge.json(plan.kept.associateWith { "1" }))
        if (request != null) next.put("sent",request.encode())
        if (next.toString() != snapshot.toString()) save(c, next)
        val msg = when {
            request != null -> "提议已提交，审核前保留你的改动"
            sent != null && ack == "no:" + sent.token -> "主机未采纳，已在本机保留"
            sent != null && ack == "yes:" + sent.token -> "主机已采纳"
            target == Role.OFFER -> "只提交提议，不接收主机设置"
            changed.isNotEmpty() -> "已应用主机设置"
            else -> "已与主机同步"
        }
        return State(target,root.getString("name").take(40), message=msg,version=version,
            pending=request?.changes?.size ?: 0, kept=plan.kept.size)
    }
}
