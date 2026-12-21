package com.kingzcheung.xime.library

import java.io.*

fun main(args: Array<String>) {
    val target=ByteArrayOutputStream()
    DataInputStream(File(args[0]).inputStream()).use {
        LanChunks.receive(LanWire(ByteArray(32)), it,target,524321L,File(args[0]+".hash").readText(),
            "00000000-0000-0000-0000-000000000000")
        check(it.read()==-1)
    }
    check(target.size()==524321)
    println("Android LanWire and LanChunks accepted Windows encrypted transfer")
}
