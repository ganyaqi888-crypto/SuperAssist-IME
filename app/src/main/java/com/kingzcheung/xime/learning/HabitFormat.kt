package com.kingzcheung.xime.learning

import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener

/** V1 is a fixed vocabulary. No strings supplied by an editor appear in the wire format.
 * Counts are device snapshots. A downloaded observation is never copied into local history.
 */
internal object HabitFormat {
    val letters = mapOf(
        'b' to "不便别办包北半变吧帮并把本杯板步比班白百般表被边部",
        'c' to "从出初吃场城处存层差常才春村次此程穿窗茶菜词车错长",
        'd' to "东但到动单多大定对带底店当得懂掉段点的第等答读都队",
        'f' to "凡分副反发复富封峰幅房放方服法福粉翻费返附非风飞饭",
        'g' to "个光公共关刚古各告国够工感改更果根格歌给该贵跟过高",
        'h' to "会候华合后和喝回好寒很忽惠或换横欢河活海画红花还黑",
        'j' to "久交今件价几加及叫家将就局接教经节见觉解记近进间际",
        'k' to "况刻口可困块客宽库康开快控款看矿科空考肯苦课跨酷靠",
        'l' to "两乐了亮六冷另啦来林楼流理留离类绿老聊蓝路轮连里领",
        'm' to "么买们吗呒呣嘸忙慢明木末梦每毛没满猫眉秒米美门面马",
        'n' to "你内农南呢哪唔嗯奶宁年弄念拿暖泥牛耐能脑诺那闹难鸟",
        'p' to "偏品坪平怕批拍拼排旁普朋泡派漂皮盆盘票篇胖苹评跑配",
        'q' to "七且企全其前区去取圈巧曲期桥气求清确秋缺请起轻青齐",
        'r' to "人仁仍任入如容染柔润热然燃瑞绕若荣融认让软",
        's' to "三上书事什使十四始实少山市所收数时是水生算设试说送",
        't' to "他停台同听图堂天太头套她它挺推提条特甜调谈跳通铁题",
        'w' to "万为五位午味围外完屋往忘我文无晚望未温物玩碗稳维问",
        'x' to "下习些修像先写向型学小想新星现笑系西许谢选雪需鞋项",
        'y' to "一与也于云以元原又右因已应意月有样用眼英要越运远鱼",
        'z' to "中主做再准只周在坐字怎总找早最正真着种自走转这重长",
        'a' to "啊阿爱按安暗奥昂",
        'e' to "额饿俄而儿二嗯",
        'o' to "哦喔欧偶",
    )
    private val digits = listOf("", "", "abc", "def", "ghi", "jkl", "mno", "pqrs", "tuv", "wxyz")
    // Stable index. Extend only by appending entries in a future protocol.
    val terms = "明天 今天 后天 昨天 周末 现在 早上 上午 中午 下午 晚上 下周 下班 上班 回来 出发 时候 时间 安排 计划 日程 会议 开会 通知 确认 收到 谢谢 大家 早安 晚安 稍等 一下 可以 好的 没事 没有 问题 处理 完成 已经 正在 稍后 需要 麻烦 帮忙 提醒 了解 知道 清楚 方便 解决 继续 开始 结束 准备 注意 修改 文件 文档 表格 数据 清单 资料 图片 发送 查看 检查 核对 版本 测试 软件 应用 开发 电脑 手机 输入 键盘 输入法 拼音 选择 候选 联想 智能 功能 更新 升级 安装 修复 优化 稳定 性能 体验 同步 网盘 备份 保存 恢复 重新 打开 关闭 连接 网络 下载 上传 设置 项目 进度 进展 方案 设计 需求 订单 报价 产品 信息 公司 工作 助手 办公 业务 服务 客户 合作 这边 那边 直接 尽快 马上 目前 最后 帮我 一起 看看 试试 觉得 比较 有点 不错 很好 喜欢 如何 什么 怎么 为什么 这样 那样 这个 那个 还是 然后 但是 所以 因为 如果 应该 一直 还有 可能 另外 到了 下次 回复 反馈 消息 沟通 联系 事情 讨论 分享 学习 练习 学校 老师 同学 课程 作业 考试 阅读 书店 图书 馆藏 研究 报告 总结 笔记 内容 重点 说明 北京 上海 广州 深圳 成都 杭州 中国 天气 预报 下雨 晴天 温度 空气 质量 环境 保护 生活 快乐 周一 周二 周三 周四 周五 周六 周日 春节 元旦 节日 新年 生日 祝福 感谢 辛苦 再见 欢迎 光临 路上 安全 顺利 加油 成功 恭喜 放假 回家 回去 回头 上次 一会 等下 等会 吃饭 早餐 午餐 晚饭 喝水 咖啡 水果 超市 东西 快递 发货 到货 收货 装车 送达 物流 包装 数量 尺寸 大小 型号 颜色 样品 采购 价格 材料 交付 生产 成本 效果 细节 调整 增加 建议 支持 负责人 记录 日历 最新 原来 清理 常用 默认 习惯 按键 文字 中文 英文 语音 翻译 办法 加上 重要 速度 识别 自动 手动 是否 感觉 不用 不要 当前 位置 操作 系统 原因 比如 代码 程序 接口 服务器 设备 后台 工具 进来 过去 过来 出去 出门 快点 到达 火车 地铁 公交 路线 地图 车站 机场 车票 旅行 出差 休息 运动 游戏 音乐 电影 电视 视频 直播 拍照 照片 朋友 家里 好久 不见 不客气 不好意思 没关系 没问题 下星期 星期天 星期一 早上好 下午好 晚上好 好了吗 怎么样 完成了 可以了 确定了 工程 评审 开通 打印 附件 结构 大学 活动 中心 尽量 用完 包括 负责 合适 办理 判断 下单 到家 迟到 出现 调试 跟进 好用 主要 查询 把握 方法 老板 排期 客服 工厂 配件 退货 确认一下 合同 进度表 上线 发布 预计 版本号 等一下 详细 价格表 型号表 资料库 有空 过后 最新版 欢迎使用 模式 朋友们 太好了 完工 先去 下来 之后 明白 不清楚 不能 确保 没时间 不知道 不了解 就是 没有问题 上午好 节日快乐 工作日 开始了 提前 通过 全部 时间表 哪个 哪些 及时 安排好 发布会".split(' ')
    private val lookup = terms.withIndex().associate { it.value to it.index }
    private val devicePattern = Regex("[a-f0-9]{32}")
    const val MAX_PAIRS = 2048
    const val MAX_VOTES = 1000000

    data class Key(val code: Char, val word: Char)
    data class Link(val left: Int, val right: Int)
    data class Counts(val keys: Map<Key,Int> = emptyMap(), val pairs: Map<Link,Int> = emptyMap())
    fun key(code: String, word: String): Key? {
        val c = code.singleOrNull() ?: return null
        val w = word.singleOrNull() ?: return null
        val group = if (c in '2'..'9') digits[c - '0'] else c.toString()
        return if (group.any { w in letters[it].orEmpty() } && !SensitiveLearning.blocked(word)) Key(c,w) else null
    }

    fun link(left: String, right: String): Link? {
        val a = lookup[left] ?: return null
        val b = lookup[right] ?: return null
        return if (SensitiveLearning.blocked(left + right)) null else Link(a,b)
    }

    fun encode(id: String, counts: Counts): ByteArray {
        require(devicePattern.matches(id))
        val keys = JSONArray()
        for ((k,n) in counts.keys.entries.sortedWith(compareBy({ it.key.code }, { it.key.word }))) {
            require(key(k.code.toString(), k.word.toString()) == k && n in 1..MAX_VOTES)
            keys.put(JSONArray().put(k.code.code).put(k.word.code).put(n))
        }
        val pairs = JSONArray()
        for ((k,n) in counts.pairs.entries.sortedWith(compareBy({ it.key.left }, { it.key.right }))) {
            require(link(terms[k.left],terms[k.right]) == k && n in 2..MAX_VOTES)
            pairs.put(JSONArray().put(k.left).put(k.right).put(n))
        }
        require(keys.length() <= 2048 && pairs.length() <= MAX_PAIRS)
        return JSONObject().put("v", 1).put("id", id).put("keys", keys).put("pairs", pairs)
            .toString().toByteArray(Charsets.UTF_8)
    }

    fun decode(id: String, bytes: ByteArray): Counts {
        require(devicePattern.matches(id) && bytes.size in 1..262144)
        val json = String(bytes, Charsets.UTF_8)
        var level = 0
        for (ch in json) {
            require(ch.code in 32..126 || ch in "\r\n\t")
            if (ch == '[' || ch == '{') level++
            if (ch == ']' || ch == '}') level--
            require(level in 0..3)
        }
        val tokener = JSONTokener(json)
        val obj = tokener.nextValue() as JSONObject
        require(level == 0 && tokener.nextClean().code == 0 && obj.length() == 4 &&
            obj.get("v") == 1 && obj.get("id") == id)
        val keys = mutableMapOf<Key,Int>()
        val pairs = mutableMapOf<Link,Int>()
        fun readRows(name: String, max: Int, consume: (Int, Int, Int) -> Unit) {
            val rows = obj.getJSONArray(name)
            require(rows.length() <= max)
            for (i in 0 until rows.length()) {
                val row = rows.getJSONArray(i)
                require(row.length() == 3)
                val n = row.get(2) as Int
                require(n in 1..MAX_VOTES)
                consume(row.get(0) as Int, row.get(1) as Int, n)
            }
        }
        readRows("keys", 2048) { a,b,n ->
            require(a in 0..127 && b in 0..65535)
            val k = key(a.toChar().toString(),b.toChar().toString()) ?: return@readRows
            require(keys.put(k,n) == null)
        }
        readRows("pairs", MAX_PAIRS) { a,b,n ->
            require(a in terms.indices && b in terms.indices && n >= 2)
            val k = link(terms[a],terms[b]) ?: return@readRows
            require(pairs.put(k,n) == null)
        }
        return Counts(keys,pairs)
    }

    fun merge(shards: Map<String,ByteArray>, self: String): Counts {
        require(shards.size <= 64 && self !in shards)
        val keys = mutableMapOf<Key,Int>()
        val pairs = mutableMapOf<Link,Int>()
        for ((id, body) in shards) {
            val peer = decode(id,body)
            for ((k,n) in peer.keys) keys[k] = ((keys[k] ?: 0) + n).coerceAtMost(MAX_VOTES)
            for ((k,n) in peer.pairs) pairs[k] = ((pairs[k] ?: 0) + n).coerceAtMost(MAX_VOTES)
        }
        return Counts(keys,pairs)
    }

    fun choose(local: Map<String,Int>, remote: Map<String,Int>): String? =
        (local.keys + remote.keys).map { word -> word to ((local[word] ?: 0) + (remote[word] ?: 0)) }
            .filter { it.second >= 4 }.sortedWith(compareByDescending<Pair<String,Int>> { it.second }
                .thenBy { it.first }).firstOrNull()?.first
}
