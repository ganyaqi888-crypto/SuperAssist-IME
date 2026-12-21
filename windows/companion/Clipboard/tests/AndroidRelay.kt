package com.kingzcheung.xime.clipboard.sync

import java.io.File

fun main(args: Array<String>) {
    val group=RelayCode.parse(File(args[0]+".code").readText())
    val value=RelayEnvelope.open(group.key, group.groupId,"00000000-0000-0000-0000-000000000000", File(args[0]+".cyr").readBytes())
    check(value?.text=="合成测试 🚚")
    println("Android RelayCode and RelayEnvelope accepted Windows CYR1")
}
