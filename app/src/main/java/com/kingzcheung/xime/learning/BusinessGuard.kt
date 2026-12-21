package com.kingzcheung.xime.learning

/** A veto on observable contradictions. A match does not certify a translation. */
internal object BusinessGuard {
    private val risk = Regex("""(?i)[0-9$￥¥€£%％]|报价|费用|金额|[价款税运付寄退货订单赔保签约金账折扣交期]|责任|承担|合同|合作|同意|承诺|客户|\b(?:price|quot\w*|pay\w*|paid|refund\w*|costs?|tax\w*|freight|ship\w*|delivery|deposit|agree\w*|orders?|contract|responsible|charge\w*|guarantee\w*|accept\w*|offer|discount|balance|liabilit\w*)\b""")
    private val split = Regex("""[。！？；，;!?\n]|[,.](?!\d)|\b(?:but|however|whereas)\b|但(?:是)?|而是""")
    private val negative = Regex("""不(?!然|过|但|仅|错|少|久)|没|无(?!论)|未(?!来)|拒绝|严禁|禁止|勿|别(?=再|发|寄|退|付)|\b(?:no|not|never|cannot|[a-z]+n't|unable|without|impossible|unacceptable|declin(?:e[ds]?|ing)|refus(?:e[ds]?|ing)|reject(?:s|ed|ing)?|exclud(?:e[ds]?|ing)|fail(?:s|ed)?|lack|insufficient|prohibit(?:ed)?|infeasible|avoid|free of|unavailable|unpaid|unwilling|non-refundable|too [a-z]+ (?:for \w+ )?to)\b""")
    private val low = Regex("""(?:不(?:能|得|可)?(?:低于|少于|小于|早于)|至少|最少|最早|最低)|\b(?:(?:no|not|cannot|can't) (?:(?:be|accept) )?(?:less|fewer|earlier|lower) than|(?:not|cannot) (?:be )?below|at least|minimum|earliest)\b""")
    private val high = Regex("""(?:不(?:能|得|可)?(?:高于|超过|多于|大于|晚于|迟于)|至多|最多|最晚|最高)|\b(?:(?:no|not|cannot|can't) (?:be )?(?:more|later|higher|greater) than|(?:not|cannot) (?:be )?(?:exceed|above)|at most|maximum|latest|up to)\b""")
    private val optional = Regex("""不用|不必|无需|不需要|没必要|\b(?:(?:not|don't|doesn't) (?:have to|need to|required|necessary)|needn't|no need)\b""")
    private val unless = Regex("""除非|\bunless\b""")
    private val entities = listOf(
        "运费|包邮|邮费|\\b(?:freight|shipping(?: costs?)?|postage)\\b",
        "税|\\b(?:vat|tax(?:es)?)\\b", "定金|订金|预付款|\\b(?:deposit|down payment)\\b",
        "尾款|\\b(?:balance|final payment)\\b","退款|退钱|\\brefund\\w*\\b",
        "换货|\\bexchang\\w*\\b","今天|\\btoday\\b","明天|\\btomorrow\\b",
        "成品|\\bfinished (?:goods|products)\\b","原料|原材料|\\braw materials?\\b",
        "保证|(?<!承)担保|\\bguarantee\\w*\\b","保险|\\binsurance\\b",
        "红色|\\bred\\b","蓝色|\\bblue\\b","样品|\\bsamples?\\b",
        "取消|\\bcancel\\w*\\b","价格|报价|\\b(?:prices?|quote|quotation)\\b"
    ).map(::Regex)
    private val days = listOf("一","二","三","四","五","六","[日天]").zip(
        listOf("mon","tue","wed","thu","fri","sat","sun")
    ).map { (cn, en) -> Regex("(?:周|星期|礼拜)$cn|\\b$en(?:sday|nesday|rsday|urday|day)?\\b") } +
        listOf(Regex("今天|今日|\\btoday\\b"), Regex("明天|明日|\\btomorrow\\b"), Regex("昨天|昨日|\\byesterday\\b"))
    private val directions = listOf(
        "降价|减价|调低|下调|降到|降至|\\b(?:decrease|decreased|reduce|reduced|lower|cut) (?:it|the|our|your|price|prices|to)\\b",
        "涨价|提价|上调|涨到|涨至|\\b(?:increase|increased|raise|raised) (?:it|the|our|your|price|prices|to)\\b"
    ).map(::Regex)
    private val timing = listOf(
        "之前|(?:周[一二三四五六日天]|定金|尾款|付款|发货|到账|交付|签收|收货|确认)前|\\bbefore\\b",
        "之后|(?:周[一二三四五六日天]|定金|尾款|付款|发货|到账|交付|签收|收货|确认)后|\\bafter\\b"
    ).map(::Regex)
    private val assessment = listOf("太低|过低|偏低|\\btoo low\\b","太高|过高|偏高|\\btoo high\\b").map(::Regex)
    private val obligation = Regex("""必须|务必|一定要|\b(?:must|mandatory|compulsory|have to|required to)\b""")
    private val permission = Regex("""可以|允许|可选|\b(?:can|may|optional|allowed to)\b""")
    private val payments = listOf(entities[2], entities[3])
    private fun reversed(a: String, b: String, terms: List<Regex>): Boolean {
        val x = ordered(a, terms)
        if (x.isEmpty()) return false
        val y = ordered(b, terms)
        return y.isNotEmpty() && x != y
    }
    private val parties = listOf("买方|买家|\\bbuyers?\\b","卖方|卖家|\\bsellers?\\b","客户|\\b(?:customers?|clients?)\\b",
        "工厂|\\bfactor(?:y|ies)\\b","我|咱|\\b(?:i|we|me|us|my|our)\\b","你|您|\\b(?:you|your)\\b").map(::Regex)
    private val currency = listOf("美元|美金|\\busd\\b","人民币|\\b(?:cny|rmb|yuan)\\b","欧元|\\beur(?:os?)?\\b","英镑|\\bgbp\\b","日元|\\bjpy\\b").map(::Regex)
    private val units = listOf("公斤|千克|\\b(?:kg|kilograms?)\\b","厘米|公分|\\b(?:cm|centimeters?)\\b","毫米|\\b(?:mm|millimeters?)\\b","工作日|\\b(?:business|working) days?\\b").map(::Regex)
    fun manual(text: String) = risk.containsMatchIn(text) || negative.containsMatchIn(text.lowercase().replace('’','\''))

    private fun ordered(s: String, patterns: List<Regex>) = patterns.flatMapIndexed { i, re ->
        re.findAll(s).map { it.range.first to i }
    }.sortedBy { it.first }.map { it.second }

    private class Facts(s: String) {
        val bounds = ordered(s, listOf(low, high))
        val exemptions = optional.findAll(s).count()
        val conditions = unless.findAll(s).count()
        val commitments = mutableListOf<Boolean>()
        val subjects = mutableListOf<Int>()
        val signs = mutableListOf<Int>()
        val objects = mutableMapOf<Int, MutableList<Int>>()
        val actors = mutableListOf<Int>()
        init {
            val clauses = split.split(s).filter { part -> part.any { it.isLetterOrDigit() } }
            for (part in clauses) {
                val count = negative.findAll(high.replace(low.replace(part, " "), " ")).count()
                for (match in entities[10].findAll(part)) commitments.add(negative.containsMatchIn(part.substring(0, match.range.first)))
                signs.add(count)
                if (count > 0 || clauses.size > 1) {
                    for ((i, re) in entities.withIndex()) if (re.containsMatchIn(part))
                        objects.getOrPut(i) { mutableListOf() }.add(count)
                }
                val roles = ordered(part, parties)
                if (roles.isNotEmpty()) subjects.add(roles.first())
                if (roles.any { it < 4 } || roles.distinct().size > 1) actors.addAll(roles.distinct())
            }
        }
    }
    fun compatible(source: String, target: String): Boolean {
        val a = source.lowercase().replace('’','\'')
        val b = target.lowercase().replace('’','\'')
        if (ordered(a, currency) != ordered(b, currency) || ordered(a, units) != ordered(b, units)) return false
        if (ordered(a, days) != ordered(b, days)) return false
        if (reversed(a, b, directions) || reversed(a, b, assessment) || reversed(a, b, timing) ||
            reversed(a, b, payments)) return false
        if (obligation.containsMatchIn(a) != obligation.containsMatchIn(b) &&
            permission.containsMatchIn(a) != permission.containsMatchIn(b)) return false
        val x = Facts(a)
        val y = Facts(b)
        if (x.commitments != y.commitments || x.bounds != y.bounds || x.exemptions != y.exemptions || x.conditions != y.conditions ||
            x.signs.sum() != y.signs.sum()) return false
        if (x.signs.sum() == 0 && !risk.containsMatchIn(a)) return true
        if (x.subjects.size == 1 && y.subjects.size == 1 &&
            x.subjects != y.subjects) return false
        if (x.actors != y.actors && (x.actors.isNotEmpty() && y.actors.isNotEmpty() ||
                (x.actors + y.actors).any { it < 4 })) return false
        if (x.signs.sum() == 0) return true
        // Match concrete fee/payment objects separately from the surrounding quote or price.
        val left = x.objects.keys.filter { it in 0..5 || it == 11 }
        val right = y.objects.keys.filter { it in 0..5 || it == 11 }
        if (left.isNotEmpty() && right.isNotEmpty() && left.toSet() != right.toSet()) return false
        for ((key, value) in x.objects) {
            val other = y.objects[key] ?: continue
            if (value.size == other.size && value != other) return false
        }
        // Conditional clauses can be fronted in either language.
        return x.conditions > 0 || x.signs.size != y.signs.size || x.signs == y.signs
    }
}
