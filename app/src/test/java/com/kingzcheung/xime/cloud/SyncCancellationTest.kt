package com.kingzcheung.xime.cloud
import kotlinx.coroutines.*
import okhttp3.OkHttpClient
import okhttp3.Request
import org.junit.Assert.*
import org.junit.Test
import java.net.ServerSocket
import java.net.InetAddress
import java.util.concurrent.TimeUnit

class SyncCancellationTest {
    @Test fun cancelInterruptsResponseBodyReadWithoutWaitingForReadTimeout()=runBlocking {
        ServerSocket(0,1,InetAddress.getLoopbackAddress()).use{server->
            val bodyStarted=CompletableDeferred<Unit>();val release=CompletableDeferred<Unit>()
            val serving=launch(Dispatchers.IO) {server.accept().use{socket->
                val reader=socket.getInputStream().bufferedReader();while(!reader.readLine().isNullOrEmpty()){}
                socket.getOutputStream().write("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nx".toByteArray());socket.getOutputStream().flush();bodyStarted.complete(Unit);release.await()
            }}
            val client=OkHttpClient.Builder().readTimeout(30,TimeUnit.SECONDS).build()
            val download=launch(Dispatchers.IO+SyncCancellation()) {
                try{SyncCancellation.execute(client.newCall(Request.Builder().url("http://127.0.0.1:${server.localPort}/").build())).use{it.body.string()}}
                catch(e:Exception){currentCoroutineContext().ensureActive();throw e}
            }
            try{withTimeout(5000){bodyStarted.await()};withTimeout(3000){download.cancelAndJoin()};assertTrue(download.isCancelled)}
            finally{release.complete(Unit);serving.join();client.connectionPool.evictAll();client.dispatcher.executorService.shutdown()}
        }
    }
}
