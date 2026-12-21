package com.kingzcheung.xime.service
import android.content.Context
import java.io.File
/** Opt-in diagnostic with no image content, URI or conversation identity. */
internal object ImageDeliveryTrace {
    @Synchronized fun mark(context: Context, stage: String) {
        runCatching {
            val root = context.getExternalFilesDir(null) ?: return
            if (!File(root, "lan-timing.enabled").exists()) return
            val target = File(root, "image-delivery-trace.txt")
            if (target.length() > 32768) target.writeText("")
            target.appendText("${System.currentTimeMillis()} $stage\n")
        }
    }
}
