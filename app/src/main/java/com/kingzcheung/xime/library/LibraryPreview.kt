package com.kingzcheung.xime.library

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import java.io.File

/** Disposable small covers. Original attachments and their hashes are never modified. */
object LibraryPreview {
    const val MAX_BYTES=512L*1024
    fun file(s:LibraryStore,r:LibraryRecord)=File(File(s.context.cacheDir,"ReplyLibraryPreviews").apply{mkdirs()},"${r.hash}.jpg")
    fun local(s:LibraryStore,r:LibraryRecord):File? = file(s,r).takeIf{it.isFile&&it.length()>0}
    @Synchronized fun generate(s:LibraryStore,r:LibraryRecord):File? {
        local(s,r)?.let{return it}
        if(r.kind!in setOf("image","video")) return null
        val source=s.file(r)?:return null
        return runCatching {
            val bitmap=if(r.kind=="video") {
                val retriever=MediaMetadataRetriever()
                try { retriever.setDataSource(source.absolutePath)
                    retriever.getScaledFrameAtTime(0,MediaMetadataRetriever.OPTION_CLOSEST_SYNC,640,640)
                } finally {retriever.release()}
            } else {
                val options=BitmapFactory.Options().apply{inJustDecodeBounds=true}
                BitmapFactory.decodeFile(source.absolutePath,options)
                if(options.outWidth<=0||options.outHeight<=0) return null
                options.inSampleSize=1
                while(maxOf(options.outWidth,options.outHeight)/options.inSampleSize>1280) options.inSampleSize*=2
                options.inJustDecodeBounds=false
                BitmapFactory.decodeFile(source.absolutePath,options)
            }?:return null
            val scale=minOf(1f,640f/maxOf(bitmap.width,bitmap.height))
            val small=Bitmap.createScaledBitmap(bitmap,maxOf(1,(bitmap.width*scale).toInt()),maxOf(1,(bitmap.height*scale).toInt()),true)
            try {
                val dest=file(s,r);val temp=File(dest.path+".new")
                try {temp.outputStream().use{check(small.compress(Bitmap.CompressFormat.JPEG,75,it))}
                    check(temp.length() in 1..MAX_BYTES);check(temp.renameTo(dest));dest
                } finally {temp.delete()}
            } finally {if(small!==bitmap)small.recycle();bitmap.recycle()}
        }.getOrNull()
    }
    @Synchronized fun accept(s:LibraryStore,r:LibraryRecord,bytes:ByteArray) {
        require(bytes.size in 1..MAX_BYTES.toInt())
        val options=BitmapFactory.Options().apply{inJustDecodeBounds=true}
        BitmapFactory.decodeByteArray(bytes,0,bytes.size,options)
        require(options.outWidth in 1..1280 && options.outHeight in 1..1280)
        val dest=file(s,r);val temp=File(dest.path+".new")
        try {temp.writeBytes(bytes);check(temp.renameTo(dest))} finally {temp.delete()}
    }
}
