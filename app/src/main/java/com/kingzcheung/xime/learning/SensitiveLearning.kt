package com.kingzcheung.xime.learning

import java.text.Normalizer
import java.util.Locale

/** A local veto on learning. Never changes the text sent to an editor. */
internal object SensitiveLearning {
    private val variants = ("隱隐 資资 體体 證证 號号 碼码 帳账 賬账 驗验 機机 電电 話话 聯联 繫系 係系 " +
        "銀银 開开 戶户 實实 醫医 歷历 詳详 斷断 檢检 寶宝 貨货 復复 護护 駕驾 駛驶 郵邮 網网 " +
        "絡络 鑰钥 錄录 個个 關关 於于 謠谣 闢辟 傳传 謗谤 誹诽 聲声 誣诬 衊蔑 幹干 與与 無无 " +
        "歡欢 愛爱 習习 慣惯 討讨 厭厌 鍾钟 慾欲 穢秽 騷骚 擾扰 亂乱 倫伦 姦奸 輪轮 賣卖 " +
        "陰阴 莖茎 擊击 殺杀 傷伤 毆殴 兇凶 脅胁 嚇吓 綁绑 搶抢 槍枪 彈弹 鬥斗 頻频 " +
        "認认 語语 沒没 過过 來来 為为 從从 輕轻 強强 態态 報报 費费 兒儿 黃黄 蕩荡 視视 " +
        "約约 戀恋 襲袭 謀谋 殘残 檔档 識识 訊讯 錢钱 點点 談谈 醜丑 輸输 設设")
        .split(' ').associate { it[0] to it[1] }

    // Use phrases where individual Chinese characters have common unrelated meanings.
    private val phrases = """
        隐私 私密 私事 私生活 私人信息 私人资料 个人信息 个人资料 个人秘密 我的秘密 保密 不能告诉
        真实姓名 实名认证 本人姓名 我的姓名 我叫 我住 家庭住址 家庭地址 收货地址 我的地址 我家地址
        详细地址 出生日期 我的生日 身份证 身分证 证件号 证件号码 护照 驾驶证 社保号 医保号
        手机号 电话号 联系电话 联系方式 联络方式 固定电话 邮箱地址 电子邮箱 我的邮箱 邮件地址
        微信号 我的微信 加我微信 我的qq qq号 支付宝账号 银行卡 信用卡 卡号 银行账号 开户行
        密码 密钥 口令 通行码 通行证 验证码 校验码 动态码 安全码 取件码 支付码 授权码 恢复码
        登录名 登录账号 我的账号 我的帐号 账号是 帐号是 病历 诊断书 检查报告 病史 就医记录
        辟谣 澄清 造谣 谣言 传谣 传闻 不实信息 不实消息 诽谤 污蔑 诬陷 冤枉我 不是我干的
        我没做过 我没有做过 我从没 我从来没 我否认 本人声明 和我无关 与我无关 关于我的
        怪癖 癖好 嗜好 私人偏好 个人偏好 个人喜好 个人爱好 个人习惯 我的习惯 我的爱好 我的喜好 我的偏好
        我喜欢 我不喜欢 我讨厌 我偏爱 我更爱 我最爱 我爱好 我习惯 我偏好 我钟爱 我迷恋
        色情 黄色网站 黄网 黄片 成人片 成人影片 成人内容 成人网站 淫秽 淫乱 淫荡 色情片 色情视频
        性爱 性交 性生活 性行为 性关系 性欲 性癖 性幻想 性偏好 性取向 性骚扰 性侵 性器官 性虐 性服务
        做爱 口交 肛交 手淫 自慰 嫖娼 卖淫 约炮 裸照 裸聊 裸体 裸露 裸视频 强奸 轮奸 乱伦
        阴茎 阴道 阴蒂 生殖器 精液 射精 高潮体验 避孕套 情趣用品 成人用品 一夜情 援交 恋童
        暴力 暴打 暴恐 血腥 凶杀 杀人 杀害 杀死 杀了 杀掉 砍人 砍死 捅人 刺杀 谋杀 行凶
        打死 打人 殴打 虐待 家暴 恐吓 威胁 绑架 斗殴 枪击 枪杀 爆炸物 炸弹 恐怖袭击
        自杀 自残 轻生 伤人 伤害我 伤害自己 抢劫 勒索 校园霸凌
        password passcode passphrase verificationcode securitycode privatekey apikey accesstoken refreshtoken
        secretkey onetimecode creditcard bankaccount socialsecurity passportnumber phonenumber emailaddress
        homeaddress myaddress myphone mysecret personalinformation privateinformation mypreference myfetish
        pornography xxxvideo sexting sexual hardcoreporn nudephoto nudevideo violence violent bloodshed murder
    """.trim().split(Regex("\\s+")).groupBy { it.first() }
    private val english = Regex("(?<![a-z])(sex|porn|xxx|nudes?|erotic|fetish|nsfw|rape|kill|suicide|otp|pin|ssn|cvv|cvc|pwd|secret|privacy|token)(?![a-z])")
    private val number = Regex("[0-9]{6}|[零一二三四五六七八九幺〇]{7}")
    private val credential = Regex("[a-z][a-z0-9]{3,}[!#$%&*]+[a-z0-9]+")
    private val compactTerms = setOf("sex", "porn", "xxx", "nsfw", "otp", "pwd", "cvv", "pin", "cvc", "ssn")

    private fun normalized(text: String) = Normalizer.normalize(text, Normalizer.Form.NFKC).lowercase(Locale.ROOT)

    private fun compact(text: String) = buildString {
        for (ch in text) if (ch.isLetterOrDigit()) append(variants[ch] ?: ch)
    }

    private fun flagged(value: String): Boolean {
        if (value.isEmpty()) return false
        if (number.containsMatchIn(value) || value in compactTerms || english.containsMatchIn(value)) return true
        for (i in value.indices) {
            val group = phrases[value[i]] ?: continue
            if (group.any { value.startsWith(it, i) }) return true
        }
        return false
    }

    /** Stateless, bounded even for very long pastes or a broken host. */
    fun blocked(text: String): Boolean {
        if (text.isEmpty()) return false
        if (text.length > 1024) return true
        val normalized = normalized(text)
        val key = compact(normalized)
        if ('@' in normalized || english.containsMatchIn(normalized) || flagged(key)) return true
        if (key.length in 4..5 && key.all { it in '0'..'9' } && key.toInt() !in 1900..2099) return true
        if (key.length in 8..64 && key.count { it in '0'..'9' } >= 3 &&
            text.any { it in 'A'..'Z' } && text.any { it in 'a'..'z' }) return true
        return credential.containsMatchIn(normalized)
    }

    /** Only accepted IME commits enter this buffer. A hit discards the tail immediately.
     * Quarantine ends after a sentence, 32 further characters, or 30 seconds idle.
     * The closing commit itself remains protected for its post-submit callbacks. */
    internal class Window(private val clock: () -> Long) {
        private var tail = ""
        private var remaining = 0
        private var last = 0L
        private var protected = false

        @Synchronized fun clear() {
            tail = ""
            remaining = 0
            protected = false
        }

        private fun expire() {
            if (clock() - last >= 30_000L) clear()
        }

        @Synchronized fun active(): Boolean {
            expire()
            return protected
        }

        @Synchronized fun preview(text: String): Boolean {
            expire()
            return remaining > 0 || blocked(text) || tail.isNotEmpty() && flagged(tail + compact(normalized(text)))
        }

        @Synchronized fun replace(prefix: String, completion: String): Boolean {
            expire()
            if (tail.isNotEmpty()) {
                val typed = compact(normalized(prefix.takeLast(64)))
                tail = if (tail.endsWith(typed)) tail.dropLast(typed.length) else ""
            }
            return accept(completion)
        }

        @Synchronized fun accept(text: String): Boolean {
            expire()
            val hit = blocked(text) || tail.isNotEmpty() && flagged(tail + compact(normalized(text)))
            protected = hit || remaining > 0
            remaining = when {
                text.endsWith("。") || text.endsWith("！") || text.endsWith("？") || text.endsWith("\n") -> 0
                hit -> 32
                else -> (remaining - text.length).coerceAtLeast(0)
            }
            tail = if (protected) "" else (tail + compact(normalized(text))).takeLast(32)
            last = clock()
            return protected
        }
    }

    private val recent = Window { System.nanoTime() / 1_000_000L }
    fun contextBlocked(): Boolean = recent.active()
    fun wouldBlock(text: String): Boolean = recent.preview(text)
    fun accepted(text: String): Boolean = recent.accept(text)
    fun replaced(prefix: String, completion: String): Boolean = recent.replace(prefix, completion)
    fun reset() = recent.clear()

    /** Only used when the native learning switch was on before a protected operation. */
    inline fun <T> guarded(setIncognito: (Boolean) -> Unit, operation: () -> T): T {
        setIncognito(true)
        try {
            return operation()
        } finally {
            setIncognito(false)
        }
    }
}
