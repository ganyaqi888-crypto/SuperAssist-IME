package com.kingzcheung.xime.cloud

/** Unknown/legacy values fail closed. Provider selection is local, never restored from a profile. */
enum class CloudProvider(val id: String, val label: String) {
    NONE("none", "仅本机"), BAIDU("baidu", "百度网盘"), WEBDAV("webdav", "坚果云 / WebDAV");
    companion object {
        fun parse(id: String?) = entries.firstOrNull { it.id == id } ?: NONE
    }
}
