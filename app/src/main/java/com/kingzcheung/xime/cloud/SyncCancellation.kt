package com.kingzcheung.xime.cloud

import kotlinx.coroutines.*
import okhttp3.Call
import okhttp3.Response
import okhttp3.ResponseBody
import okio.BufferedSource
import okio.ForwardingSource
import okio.buffer
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.CoroutineContext

/** Carries the current synchronization job into blocking HTTP and streaming code. */
internal class SyncCancellation : ThreadContextElement<Job?>, AbstractCoroutineContextElement(Key) {
    companion object Key : CoroutineContext.Key<SyncCancellation> {
        private val active = ThreadLocal<Job?>()
        fun check() { active.get()?.ensureActive() }
        @OptIn(InternalCoroutinesApi::class)
        fun execute(call: Call): Response {
            val job=active.get()
            job?.ensureActive()
            val registration=job?.invokeOnCompletion(onCancelling=true,invokeImmediately=true) { cause -> if(cause!=null) call.cancel() }
            try {
                val response=call.execute()
                try { job?.ensureActive() } catch(e:CancellationException) { response.close();throw e }
                val body=response.body
                val source=object:ForwardingSource(body.source()) {
                    override fun close() { try { super.close() } finally { registration?.dispose() } }
                }.buffer()
                return response.newBuilder().body(object:ResponseBody() {
                    override fun contentType()=body.contentType()
                    override fun contentLength()=body.contentLength()
                    override fun source():BufferedSource=source
                }).build()
            } catch(e:Exception) { registration?.dispose();job?.ensureActive();throw e }
        }
    }
    override fun updateThreadContext(context:CoroutineContext):Job? { val before=active.get();active.set(context[Job]);return before }
    override fun restoreThreadContext(context:CoroutineContext,oldState:Job?) { active.set(oldState) }
}
