package com.kingzcheung.xime.library

/** Same revision graph and scope markers as Windows. Empty/legacy categories
 * keep their members in all views. No migration writes are needed. */
internal object LibraryGroups {
    val types = listOf("text", "image", "video", "file")
    fun scope(group: LibraryRecord) = when (group.text) {
        "gallery:image" -> "image"
        "gallery:video" -> "video"
        "gallery:file" -> "file"
        else -> "text"
    }
    fun marker(type: String): String {
        require(type in types)
        return if (type == "text") "" else "gallery:$type"
    }
    fun active(heads: List<LibraryRecord>, kind: String = ""): List<LibraryRecord> {
        val referenced = if (kind.isEmpty()) emptySet() else heads.asSequence()
            .filter { !it.deleted && it.kind == kind }.map { it.category }.toSet()
        return heads.asSequence().filter { it.kind == "category" && !it.deleted }
            .sortedWith(compareByDescending<LibraryRecord> { it.time }.thenByDescending { it.revision })
            .distinctBy { it.id }
            .filter { kind.isEmpty() || scope(it) == kind || it.id in referenced }
            .sortedWith(compareBy<LibraryRecord> { it.title }.thenBy { it.id }).toList()
    }
    // A member can arrive before its group. Editing just its title must not sever that link.
    fun initial(groups: List<LibraryRecord>, kind: String, selected: String, old: LibraryRecord?): String =
        if (old != null && old.kind == kind && kind != "category") old.category
        else assignment(groups,kind,selected)
    fun assignment(groups: List<LibraryRecord>, kind: String, selected: String, old: LibraryRecord? = null): String {
        if (kind == "category" || selected.isEmpty()) return ""
        return groups.firstOrNull { it.id == selected && !it.deleted && it.kind == "category" &&
            (scope(it) == kind || old?.let { r -> r.kind == kind && r.category == selected } == true) }?.id.orEmpty()
    }
    fun checkName(groups: List<LibraryRecord>, type: String, title: String, old: LibraryRecord?) {
        val clean = title.trim()
        require(clean.length in 1..60 && clean.none { it.isISOControl() } &&
            clean !in setOf("未分组", "全部分组", "所有分类", "未分类")) { "请输入 1 至 60 个字符，避开系统分类名" }
        require(groups.none { it.kind == "category" && !it.deleted && it.id != old?.id &&
            scope(it) == type && it.title.trim().equals(clean, ignoreCase = true) }) { "此类型下已有同名分类" }
    }
}
