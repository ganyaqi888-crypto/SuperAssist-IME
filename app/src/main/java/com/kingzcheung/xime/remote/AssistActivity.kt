package com.kingzcheung.xime.remote

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.app.NotificationManager
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.RectF
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import com.kingzcheung.xime.platform.AndroidPlatform
import android.os.Bundle
import android.os.SystemClock
import android.provider.Settings
import android.provider.MediaStore
import android.content.ContentValues
import android.widget.Toast
import android.text.InputType
import android.view.MotionEvent
import android.view.Gravity
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowManager
import android.widget.Button
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.kingzcheung.xime.R
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.ByteBuffer

class AssistActivity : ComponentActivity() {
    private val uiScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var connectionJob: Job? = null
    private var discoveryJob: Job? = null
    private var remote = false
    private var visibleFrame: ByteArray? = null
    private var player: AssistPlayer? = null
    private var fallbackRequested = false
    private lateinit var stats: TextView
    private lateinit var qualityButton: Button
    private var mode = 0
    private val modes = listOf("智能", "极速", "高清", "极清")
    private var rendered = 0
    private var latency = "测量中"
    private var ackAt = 0L
    private val outbound = java.util.concurrent.Executors.newSingleThreadExecutor()
    private fun transmit(peer: AssistLink, type: Int, bytes: ByteArray) {
        if (!outbound.isShutdown) outbound.execute {
            try { peer.send(type, bytes) } catch (_: Exception) { peer.close() }
        }
    }
    private fun clearVideo() {
        player?.close()
        player = null
        frameRevision = null
        visibleFrame = null
        screen.setImageDrawable(null)
        enableKeys(false)
        sendDraft.isEnabled = false
    }
    private fun switchToJpeg(peer: AssistLink) {
        if (viewer !== peer || fallbackRequested) return
        fallbackRequested = true
        clearVideo()
        status.visibility = View.VISIBLE
        status.text = "正在切换到兼容画面…"
        transmit(peer, AssistLink.JPEG_ONLY, byteArrayOf())
    }
    private fun video(peer: AssistLink, data: ByteArray) {
        if (fallbackRequested) return
        val buf = ByteBuffer.wrap(data)
        val rev = buf.long
        buf.long
        val w = buf.int
        val h = buf.int
        val n = buf.int
        require(w in 8..2400 && h in 8..2400 && n in 0..65536 && n < buf.remaining())
        if (player?.revision != rev) {
            require(n > 0)
            clearVideo()
            val config = ByteArray(n).also { buf.get(it) }
            val next = AssistPlayer(screen.parent as FrameLayout, dp(52), rev, w, h, config, {
                if (viewer === peer && player?.revision == rev) {
                    rendered++
                    if (frameRevision != rev) {
                        frameRevision = rev
                        enableKeys(true)
                        sendDraft.isEnabled = pendingText == null
                        status.visibility = View.GONE
                    }
                }
            }, { switchToJpeg(peer) })
            player = next
            next.open()
        } else require(n == 0)
        player?.push(buf)
        val now = SystemClock.elapsedRealtime()
        if (now - ackAt >= 40) {
            ackAt = now
            transmit(peer, AssistLink.ACK, data.copyOf(16))
        }
    }
    private var heartbeat: Job? = null
    private var expiry: Job? = null
    @Volatile private var listener: ServerSocket? = null
    @Volatile private var connecting: Socket? = null
    private var offered: AssistLink? = null
    private var viewer: AssistLink? = null
    private var approval: AlertDialog? = null
    private var viewerOpen = false
    private lateinit var status: TextView
    private lateinit var screen: ImageView
    private lateinit var draft: EditText
    private lateinit var sendDraft: Button
    private lateinit var navigation: LinearLayout
    private fun enableKeys(enabled: Boolean) {
        for (i in 0 until navigation.childCount) {
            val key = navigation.getChildAt(i)
            key.isEnabled = enabled && (i == 0 || viewer?.enhanced == true)
            key.alpha = if (key.isEnabled) 1f else 0.35f
        }
    }
    private var pendingText: String? = null
    private var frameRevision: Long? = null
    private lateinit var toolsPanel: LinearLayout
    private lateinit var handle: Button
    private val viewerBack = object : OnBackPressedCallback(false) {
        override fun handleOnBackPressed() {
            when {
                toolsPanel.visibility == View.VISIBLE -> togglePanel(false)
                viewer != null -> togglePanel(true)
                else -> { disconnect(); home("已结束连接。") }
            }
        }
    }

    private val notifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) offer()
        else status.text = "需要通知权限，协助期间才能在本机显示停止入口。"
    }

    private val projection = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val connection = offered
        offered = null
        expiry?.cancel()
        val grant = result.data
        if (connection == null || result.resultCode != Activity.RESULT_OK || grant == null) {
            runCatching { connection?.close() }
            home("屏幕共享未开始。")
            return@registerForActivityResult
        }
        try {
            AssistHostService.start(this, grant, connection)
            home("共享已启动。下拉通知栏可停止。")
            moveTaskToBack(true)
        } catch (_: Exception) {
            home("无法启动屏幕共享，请重新创建邀请。")
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        onBackPressedDispatcher.addCallback(this, viewerBack)
        home()
    }

    override fun onResume() {
        super.onResume()
        if (AssistHostService.isActive() && !viewerOpen) home("正在接受远程协助。")
    }

    private fun home(message: String = "需要帮忙的手机先点「接受协助」，另一台点「查找手机」。") {
        if (viewerOpen) {
            viewerBack.isEnabled = false
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            WindowCompat.getInsetsController(window, window.decorView).show(WindowInsetsCompat.Type.systemBars())
            screen.setImageDrawable(null)
        }
        viewerOpen = false
        val layout = column()
        status = text(layout, message)
        if (checkSelfPermission(Manifest.permission.INTERNET) != PackageManager.PERMISSION_GRANTED) {
            status.text = "此安装包的 Android 网络权限不可用。"
        } else if (AssistHostService.isActive()) {
            button(layout, "停止协助") {
                AssistHostService.stopActive()
                finish()
            }
        } else {
            val modes = LinearLayout(this)
            layout.addView(modes)
            for (distant in listOf(false, true)) {
                button(modes, if (distant) "异地连接" else "同一 Wi-Fi") {
                    if (remote != distant) { remote = distant; home() }
                }.apply {
                    layoutParams = LinearLayout.LayoutParams(0, dp(50), 1f).apply { setMargins(dp(3),0,dp(3),0) }
                    isSelected = remote == distant
                    if (!isSelected) {
                        backgroundTintList = android.content.res.ColorStateList.valueOf(0xffe5edf4.toInt())
                        setTextColor(0xff25435b.toInt())
                    }
                }
            }
            text(layout, "在需要帮助的手机上")
            button(layout, "接受协助", ::requestOffer)
            text(layout, "在帮忙操作的手机上")
            button(layout, "查找手机", ::findPhones)
            text(layout, "每次共享需对方确认。普通画面可截图，点 ••• 可保存画面。共享方可从通知栏随时停止。")
            if (remote) {
                text(layout, "两台手机都选异地。若当前 Wi-Fi 无法直连，可切换到手机流量后重试。邀请有效期 2 分钟，过期的加密邀请会在下次发起时覆盖。")
            }
        }
        setContentView(ScrollView(this).apply { addView(layout) })
    }

    private fun requestOffer() {
        if (AssistControl.current == null) {
            AlertDialog.Builder(this).setTitle("启用远程协助服务")
                .setMessage("在 Android 无障碍设置里启用「${getString(R.string.remote_assist_title)}」，返回后点「接受协助」。")
                .setNegativeButton("取消", null)
                .setPositiveButton("打开设置") { _, _ -> startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }
                .show()
            return
        }
        if (AndroidPlatform.postNotifications &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        else offer()
    }

    private fun discovery(): AssistDiscovery? {
        val service = runCatching { AssistDiscovery(applicationContext) }.getOrNull()
        if (service == null) {
            status.text = "请检查「换机与加密备份」中的配对状态。两台手机需要完成同一份加密配对。"
            return null
        }
        if (service.address(remote) == null) {
            status.text = if (remote) "当前网络缺少异地直连所需的 IPv6 地址。请换用手机流量或支持 IPv6 的 Wi-Fi。" else "请先连接 Wi-Fi。"
            return null
        }
        return service
    }

    private fun findPhones() {
        val discovery = discovery() ?: return
        val layout = column()
        status = text(layout, "正在查找…请在另一台手机上点「接受协助」。")
        val phones = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        layout.addView(phones)
        button(layout, "返回") { disconnect(); home() }
        setContentView(ScrollView(this).apply { addView(layout) })
        val distant = remote
        discoveryJob = uiScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    discovery.find(distant) { phone ->
                        withContext(Dispatchers.Main.immediate) {
                            status.text = "选择要协助的手机"
                            button(phones, "${phone.name}  ·  请求协助") { connect(phone) }
                        }
                    }
                }
                if (phones.childCount == 0) {
                    status.text = "没有找到邀请。请确认另一台手机已点「接受协助」，两边选择了相同的连接方式。"
                    button(phones, "重新查找", ::findPhones)
                }
            } catch (_: Exception) {
                if (isActive) home("查找失败，请检查网络和设备配对后重试。")
            }
        }
    }

    private fun offer() {
        if (connectionJob?.isActive == true || offered != null) return
        val manager = getSystemService(NotificationManager::class.java)
        if (!manager.areNotificationsEnabled() ||
            manager.getNotificationChannel(AssistHostService.CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE
        ) {
            status.text = "请打开超级助手的远程协助通知，保留停止入口。"
            return
        }
        val discovery = discovery() ?: return
        val distant = remote
        val address = discovery.address(distant) ?: return
        val packet = discovery.create(address)
        val invitation = discovery.read(packet, distant)
        val layout = column()
        status = text(layout, "正在等待协助 · 2 分钟内有效\n请在另一台手机上点「查找手机」，选择「${invitation.name}」。")
        button(layout, "取消邀请") { disconnect(); home("邀请已取消。") }
        setContentView(layout)
        expiry = uiScope.launch {
            delay(120_000)
            disconnect()
            home("本次邀请已过期。")
        }
        connectionJob = uiScope.launch {
            try {
                val connection = withContext(Dispatchers.IO) {
                    ServerSocket().use { server ->
                        listener = server
                        check(isActive)
                        server.bind(InetSocketAddress(address, AssistLink.PORT), 1)
                        discoveryJob = uiScope.launch(Dispatchers.IO) {
                            try {
                                discovery.announce(packet, distant)
                            } catch (_: Exception) {
                                if (isActive) server.close()
                            }
                        }
                        val socket = server.accept()
                        connecting = socket
                        try {
                            check(isActive)
                            AssistLink.open(socket, invitation.secret, host = true)
                        } catch (error: Exception) {
                            socket.close()
                            throw error
                        }
                    }
                }
                offered = connection
                discoveryJob?.cancel()
                listener = null
                connecting = null
                expiry?.cancel()
                expiry = uiScope.launch {
                    delay(55_000)
                    disconnect()
                    home("本次连接等待确认超时。")
                }
                approval = AlertDialog.Builder(this@AssistActivity)
                    .setTitle("允许本次远程协助？")
                    .setMessage("一台已配对的手机请求查看整个屏幕，可截图、点按、滑动、返回、回到桌面、查看最近任务和输入。请确认是你认识的人发起的请求。共享期间可从通知栏停止。")
                    .setNegativeButton("拒绝") { _, _ -> disconnect(); home("已拒绝连接。") }
                    .setPositiveButton("允许并共享") { _, _ -> requestProjection() }
                    .setOnCancelListener { disconnect(); home("已取消连接。") }
                    .show()
            } catch (_: Exception) {
                if (isActive) {
                    disconnect()
                    home("邀请连接失败，请重新生成。")
                }
            }
        }
    }

    private fun requestProjection() {
        val manager = getSystemService(MediaProjectionManager::class.java)
        val intent = if (AndroidPlatform.screenCaptureConfig) manager.createScreenCaptureIntent(
            MediaProjectionConfig.createConfigForDefaultDisplay(),
        ) else manager.createScreenCaptureIntent()
        projection.launch(intent)
    }

    private fun connect(phone: AssistDiscovery.Offer) {
        if (connectionJob?.isActive == true) return
        discoveryJob?.cancel()
        if (System.currentTimeMillis() >= phone.until) {
            home("邀请已过期，请对方重新点「接受协助」。")
            return
        }
        viewerLayout()
        connectionJob = uiScope.launch {
            try {
                val peer = withContext(Dispatchers.IO) {
                    val socket = Socket()
                    connecting = socket
                    try {
                        check(isActive)
                        socket.connect(InetSocketAddress(phone.address, AssistLink.PORT), 8_000)
                        AssistLink.open(socket, phone.secret, host = false).also {
                            it.readTimeout(60_000)
                        }
                    } catch (error: Exception) {
                        socket.close()
                        throw error
                    }
                }
                connecting = null
                viewer = peer
                status.text = "等待对方同意并在 Android 确认共享…"
                var approved = false
                while (isActive) {
                    val message = withContext(Dispatchers.IO) { peer.read() }
                    when (message.type) {
                        AssistLink.START -> if (!approved) {
                            peer.readTimeout(AssistLink.TIMEOUT_MS)
                            approved = true
                            status.text = "协助已连接，等待画面…"
                            heartbeat = uiScope.launch(Dispatchers.IO) {
                                try {
                                    while (isActive) {
                                        peer.send(AssistLink.PING, ByteBuffer.allocate(8).putLong(SystemClock.elapsedRealtime()).array())
                                        delay(1_000)
                                    }
                                } catch (_: Exception) {
                                    peer.close()
                                }
                            }
                        }
                        AssistLink.VIDEO -> if (approved && peer.streaming) {
                            runCatching { video(peer, message.data) }.onFailure { switchToJpeg(peer) }
                        }
                        AssistLink.FRAME -> if (approved && message.data.size > 8) {
                            if (player != null) clearVideo()
                            val bitmap = withContext(Dispatchers.Default) {
                                decodeFrame(message.data)
                            }
                            if (bitmap != null) {
                                frameRevision = ByteBuffer.wrap(message.data).long
                                screen.setImageBitmap(bitmap)
                                visibleFrame = message.data
                                rendered++
                                enableKeys(true)
                                sendDraft.isEnabled = pendingText == null
                                status.visibility = View.GONE
                            }
                        }
                        AssistLink.PAUSED -> if (approved) {
                            clearVideo()
                            frameRevision = null
                            screen.setImageDrawable(null)
                            visibleFrame = null
                            togglePanel(false)
                            status.visibility = View.VISIBLE
                            enableKeys(false)
                            sendDraft.isEnabled = false
                            status.text = "共享已暂停\n当前页面受保护或无法识别窗口。\n请对方在手机上切回普通应用。"
                        }
                        AssistLink.TEXT_RESULT -> if (pendingText != null) {
                            val inserted = message.data.singleOrNull()?.toInt() == 1
                            if (inserted && draft.text.toString() == pendingText) draft.text.clear()
                            if (inserted) togglePanel(false)
                            else draft.error = "请先点开对方的普通输入框并使用超级助手键盘。"
                            pendingText = null
                            sendDraft.isEnabled = frameRevision != null
                        }
                        AssistLink.PING -> if (message.data.size == 8) {
                            latency = "${SystemClock.elapsedRealtime() - ByteBuffer.wrap(message.data).long} ms"
                        }
                        else -> break
                    }
                }
            } catch (_: Exception) {
                // An expired, refused, or disconnected session returns to the start screen.
            } finally {
                if (isActive) {
                    disconnect()
                    home("协助已结束或连接失败。")
                }
            }
        }
    }

    private fun viewerLayout() {
        viewerOpen = true
        pendingText = null
        frameRevision = null
        viewerBack.isEnabled = true
        window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val layout = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        screen = ImageView(this).apply { scaleType = ImageView.ScaleType.FIT_CENTER }
        val barHeight = dp(52)
        layout.addView(screen, FrameLayout.LayoutParams(-1, -1).apply { bottomMargin = barHeight })
        navigation = LinearLayout(this).apply { gravity = Gravity.CENTER }
        layout.addView(navigation, FrameLayout.LayoutParams(-1, barHeight, Gravity.BOTTOM))
        fun key(label: String, action: Int) {
            navigation.addView(Button(this).apply {
                text = label
                contentDescription = "对方手机，$label"
                setTextColor(Color.WHITE)
                setBackgroundColor(Color.TRANSPARENT)
                setPadding(0, 0, 0, 0)
                setOnClickListener { send(action) }
            }, LinearLayout.LayoutParams(0, -1, 1f))
        }
        key("◁  返回", AssistLink.BACK)
        key("○  主页", AssistLink.HOME)
        key("□  最近任务", AssistLink.RECENTS)
        enableKeys(false)
        status = TextView(this).apply {
            text = "正在连接…"
            setTextColor(Color.WHITE)
            textSize = 17f
            gravity = Gravity.CENTER
        }
        layout.addView(status, FrameLayout.LayoutParams(-1, -2, Gravity.CENTER))
        toolsPanel = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Color.WHITE)
            visibility = View.GONE
            val gap = dp(12)
            setPadding(gap, gap, gap, gap)
        }
        layout.addView(toolsPanel, FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM))
        androidx.core.view.ViewCompat.setOnApplyWindowInsetsListener(layout) { _, insets ->
            val keyboard = insets.getInsets(WindowInsetsCompat.Type.ime()).bottom
            toolsPanel.translationY = -keyboard.toFloat()
            insets
        }
        draft = edit(toolsPanel, "填入对方当前输入框", InputType.TYPE_CLASS_TEXT)
        fallbackRequested = false
        mode = 0
        latency = "测量中"
        rendered = 0
        stats = text(toolsPanel, "连接后显示帧率和往返延迟")
        qualityButton = button(toolsPanel, "画质 · 智能") {
            val peer = viewer ?: return@button
            AlertDialog.Builder(this).setTitle("画质 · 目标长边")
                .setItems(arrayOf("智能 · 1920 自动码率", "极速 · 1280", "高清 · 1920", "极清 · 2400")) { _, index ->
                    if (viewer === peer && player != null) {
                        mode = index
                        qualityButton.text = "画质 · ${modes[index]}"
                        transmit(peer, AssistLink.QUALITY, byteArrayOf(index.toByte()))
                        togglePanel(false)
                    }
                }.show()
        }.apply { visibility = View.GONE }
        val sessionStats = stats
        uiScope.launch {
            var since = SystemClock.elapsedRealtime()
            while (viewerOpen && stats === sessionStats) {
                delay(1000)
                if (!viewerOpen || stats !== sessionStats) break
                val now = SystemClock.elapsedRealtime()
                val fps = rendered * 1000L / (now - since).coerceAtLeast(1)
                rendered = 0
                since = now
                val format = player?.let { "H.264  ${it.width} × ${it.height}" }
                    ?: if (visibleFrame != null) "JPEG 兼容" else "等待画面"
                stats.text = "$format    $fps 帧/秒\n往返延迟  $latency"
                qualityButton.visibility = if (player != null) View.VISIBLE else View.GONE
            }
        }
        val buttons = LinearLayout(this)
        toolsPanel.addView(buttons)
        sendDraft = button(buttons, "填入文字") {
            val value = draft.text.toString()
            val bytes = value.encodeToByteArray()
            if (bytes.size in 1..AssistLink.MAX_TEXT_BYTES) {
                pendingText = value
                sendDraft.isEnabled = false
                send(AssistLink.TEXT, bytes)
            } else draft.error = "请输入文字，单次最多 4096 字节。"
        }.apply { isEnabled = false }
        if (AndroidPlatform.mediaStoreDownloads) button(buttons, "截图") { saveFrame() }
        button(buttons, "结束") { disconnect(); home("协助已结束。") }
        button(buttons, "收起") { togglePanel(false) }
        handle = floatingMenu(layout)
        var start: Pair<Float, Float>? = null
        var startedOn: Long? = null
        var downAt = 0L
        var dragging = false
        var lastMove = 0L
        var lastPoint: Pair<Float, Float>? = null
        val slop = ViewConfiguration.get(this).scaledTouchSlop
        fun segment(kind: Int, point: Pair<Float, Float>) {
            val origin = start ?: return
            if (startedOn != frameRevision) return
            send(AssistLink.DRAG, ByteBuffer.allocate(17).put(kind.toByte()).putFloat(origin.first)
                .putFloat(origin.second).putFloat(point.first).putFloat(point.second).array())
            lastPoint = point
        }
        screen.setOnTouchListener { _, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    if (toolsPanel.visibility == View.VISIBLE) {
                        togglePanel(false)
                        start = null
                        return@setOnTouchListener true
                    }
                    start = position(event)
                    dragging = false
                    lastPoint = null
                    startedOn = frameRevision
                    downAt = SystemClock.uptimeMillis()
                }
                MotionEvent.ACTION_MOVE -> {
                    val origin = start
                    val point = position(event)
                    if (origin != null && point != null && viewer?.streaming == true &&
                        startedOn == frameRevision && event.eventTime - lastMove >= 15 &&
                        (dragging || kotlin.math.hypot((point.first - origin.first) * screen.width,
                            (point.second - origin.second) * screen.height) > slop)) {
                        segment(if (dragging) 1 else 0, point)
                        dragging = true
                        lastMove = event.eventTime
                    }
                }
                MotionEvent.ACTION_UP -> {
                    val destination = position(event)
                    val origin = start
                    if (dragging) {
                        (destination ?: lastPoint)?.let { segment(2, it) }
                        dragging = false
                    } else if (origin != null && destination != null && startedOn == frameRevision) {
                        val duration = (SystemClock.uptimeMillis() - downAt).coerceIn(35, 800).toInt()
                        send(AssistLink.TOUCH, ByteBuffer.allocate(20).putFloat(origin.first).putFloat(origin.second)
                            .putFloat(destination.first).putFloat(destination.second).putInt(duration).array())
                        screen.performClick()
                    }
                    start = null
                }
                MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_POINTER_DOWN -> {
                    if (dragging) lastPoint?.let { segment(2, it) }
                    dragging = false
                    start = null
                }
            }
            true
        }
        setContentView(layout)
        immersive()
    }

    private fun dp(size: Int) = (size * resources.displayMetrics.density).toInt()

    private fun immersive() {
        WindowCompat.getInsetsController(window, window.decorView).apply {
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            hide(WindowInsetsCompat.Type.systemBars())
        }
    }

    private fun togglePanel(show: Boolean) {
        toolsPanel.visibility = if (show) View.VISIBLE else View.GONE
        handle.visibility = if (show) View.GONE else View.VISIBLE
        if (!show) {
            draft.clearFocus()
            WindowCompat.getInsetsController(window, draft).hide(WindowInsetsCompat.Type.ime())
            immersive()
        }
    }

    private fun floatingMenu(layout: FrameLayout): Button {
        val menu = Button(this).apply {
            text = "•••"
            contentDescription = "远程协助菜单，拖动可移动"
            setPadding(0, 0, 0, 0)
            setTextColor(Color.WHITE)
            background = android.graphics.drawable.GradientDrawable().apply {
                shape = android.graphics.drawable.GradientDrawable.OVAL
                setColor(0x99000000.toInt())
                setStroke(dp(1), 0x88ffffff.toInt())
            }
            setOnClickListener { togglePanel(true) }
        }
        layout.addView(menu, FrameLayout.LayoutParams(dp(44), dp(44), Gravity.TOP or Gravity.END).apply {
            topMargin = dp(72)
            marginEnd = dp(8)
        })
        var originX = 0f
        var originY = 0f
        var offsetX = 0f
        var offsetY = 0f
        var moved = false
        val slop = ViewConfiguration.get(this).scaledTouchSlop
        menu.setOnTouchListener { view, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    originX = event.rawX
                    originY = event.rawY
                    offsetX = originX - view.x
                    offsetY = originY - view.y
                    moved = false
                }
                MotionEvent.ACTION_MOVE -> {
                    moved = moved || kotlin.math.hypot(event.rawX - originX, event.rawY - originY) > slop
                    if (moved) {
                        view.x = (event.rawX - offsetX).coerceIn(0f, (layout.width - view.width).coerceAtLeast(0).toFloat())
                        view.y = (event.rawY - offsetY).coerceIn(0f, (screen.height - view.height).coerceAtLeast(0).toFloat())
                    }
                }
                MotionEvent.ACTION_UP -> if (!moved) view.performClick()
            }
            true
        }
        return menu
    }

    private fun decodeFrame(bytes: ByteArray): android.graphics.Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 8, bytes.size - 8, bounds)
        if (bounds.outWidth !in 1..AssistLink.HD_EDGE || bounds.outHeight !in 1..AssistLink.HD_EDGE) return null
        return BitmapFactory.decodeByteArray(bytes, 8, bytes.size - 8)
    }

    private fun position(event: MotionEvent): Pair<Float, Float>? {
        val bounds = player?.bounds ?: run {
            val drawable = screen.drawable ?: return null
            RectF(drawable.bounds).also { screen.imageMatrix.mapRect(it) }
        }
        if (!bounds.contains(event.x, event.y)) return null
        return ((event.x - bounds.left) / bounds.width()) to ((event.y - bounds.top) / bounds.height())
    }

    private fun send(type: Int, data: ByteArray = byteArrayOf()) {
        val peer = viewer ?: return
        val shown = frameRevision ?: return
        val command = ByteBuffer.allocate(8).putLong(shown).array() + data
        transmit(peer, type, command)
    }

    @androidx.annotation.RequiresApi(29)
    private fun saveFrame() {
        val bytes = visibleFrame
        val bitmap = if (frameRevision != null) runCatching { player?.bitmap() }.getOrNull() else null
        if ((bytes == null && bitmap == null) || frameRevision == null) {
            Toast.makeText(this, "暂无可保存的共享画面", Toast.LENGTH_SHORT).show()
            return
        }
        togglePanel(false)
        uiScope.launch {
            val saved = withContext(Dispatchers.IO) {
                runCatching {
                    val values = ContentValues().apply {
                        put(MediaStore.Images.Media.DISPLAY_NAME, "Assist_${System.currentTimeMillis()}.jpg")
                        put(MediaStore.Images.Media.MIME_TYPE, "image/jpeg")
                        put(MediaStore.Images.Media.RELATIVE_PATH, "Pictures/SuperAssist")
                        put(MediaStore.Images.Media.IS_PENDING, 1)
                    }
                    val uri = requireNotNull(contentResolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values))
                    try {
                        requireNotNull(contentResolver.openOutputStream(uri)).use {
                            if (bitmap != null) check(bitmap.compress(android.graphics.Bitmap.CompressFormat.JPEG, 95, it))
                            else if (bytes != null) it.write(bytes, 8, bytes.size - 8)
                        }
                        values.clear()
                        values.put(MediaStore.Images.Media.IS_PENDING, 0)
                        check(contentResolver.update(uri, values, null, null) == 1)
                    } catch (error: Exception) {
                        contentResolver.delete(uri, null, null)
                        throw error
                    }
                }.isSuccess
            }
            Toast.makeText(this@AssistActivity, if (saved) "已保存到相册 · SuperAssist" else "保存失败，请检查存储空间", Toast.LENGTH_SHORT).show()
        }
    }

    private fun disconnect() {
        if (viewerOpen) clearVideo()
        visibleFrame = null
        discoveryJob?.cancel()
        approval?.dismiss()
        approval = null
        expiry?.cancel()
        connectionJob?.cancel()
        heartbeat?.cancel()
        runCatching { listener?.close() }
        runCatching { connecting?.close() }
        runCatching { offered?.close() }
        runCatching { viewer?.close() }
        listener = null
        connecting = null
        offered = null
        viewer = null
    }

    override fun onStop() {
        if (viewerOpen) {
            disconnect()
            home("控制端离开页面，协助已结束。")
        }
        super.onStop()
    }

    override fun onDestroy() {
        disconnect()
        uiScope.cancel()
        outbound.shutdownNow()
        super.onDestroy()
    }

    private fun column() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        val padding = dp(20)
        setBackgroundColor(0xfff6f9fc.toInt())
        setPadding(padding, padding, padding, padding)
        androidx.core.view.ViewCompat.setOnApplyWindowInsetsListener(this) { view, insets ->
            val bars = insets.getInsets(androidx.core.view.WindowInsetsCompat.Type.systemBars() or
                androidx.core.view.WindowInsetsCompat.Type.displayCutout() or
                androidx.core.view.WindowInsetsCompat.Type.ime())
            view.setPadding(padding + bars.left, padding + bars.top, padding + bars.right, padding + bars.bottom)
            insets
        }
        text(this, getString(R.string.remote_assist_title)).apply {
            textSize = 23f
            setTextColor(0xff132e47.toInt())
            setTypeface(typeface, android.graphics.Typeface.BOLD)
        }
    }

    private fun text(layout: LinearLayout, label: String) = TextView(this).apply {
        text = label
        textSize = 16f
        setTextColor(0xff405974.toInt())
        setPadding(dp(4), dp(16), dp(4), dp(10))
        setLineSpacing(dp(3).toFloat(), 1f)
        layout.addView(this)
    }

    private fun button(layout: LinearLayout, label: String, action: () -> Unit) = Button(this).apply {
        text = label
        isAllCaps = false
        textSize = 15f
        setTextColor(Color.WHITE)
        setPadding(dp(4), dp(6), dp(4), dp(6))
        minimumWidth = 0
        minWidth = 0
        val tint = if (label == "结束" || label == "停止协助") 0xffb43240.toInt() else 0xff086e76.toInt()
        background = android.graphics.drawable.RippleDrawable(
            android.content.res.ColorStateList.valueOf(0x44ffffff),
            android.graphics.drawable.GradientDrawable().apply {
                cornerRadius = dp(14).toFloat()
                setColor(tint)
            }, null)
        backgroundTintList = null
        setOnClickListener { action() }
        val horizontal = layout.orientation == LinearLayout.HORIZONTAL
        layout.addView(this, LinearLayout.LayoutParams(if (horizontal) 0 else -1, -2, if (horizontal) 1f else 0f).apply {
            setMargins(dp(3), dp(5), dp(3), dp(5))
        })
    }

    private fun edit(layout: LinearLayout, label: String, type: Int) = EditText(this).apply {
        hint = label
        inputType = type
        setSingleLine(true)
        layout.addView(this)
    }
}
