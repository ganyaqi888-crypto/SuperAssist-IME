package com.kingzcheung.xime.remote

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class AssistLinkTest {
    @Test
    fun authenticatedPeersExchangeCommandsInBothDirections() {
        val secret = AssistLink.secret(AssistLink.invitation())
        val phrase = "你好".encodeToByteArray()
        withPeer { server, client ->
            val host = server.submit {
                client.accept().use { socket ->
                    AssistLink.open(socket, secret, host = true).use { link ->
                        link.send(AssistLink.START)
                        val text = link.read()
                        assertEquals(AssistLink.TEXT, text.type)
                        assertArrayEquals(phrase, text.data)
                        link.send(AssistLink.TEXT_RESULT, byteArrayOf(1))
                    }
                }
            }
            Socket(InetAddress.getLoopbackAddress(), client.localPort).use { socket ->
                AssistLink.open(socket, secret, host = false).use { link ->
                    assertEquals(AssistLink.START, link.read().type)
                    link.send(AssistLink.TEXT, phrase)
                    val result = link.read()
                    assertEquals(AssistLink.TEXT_RESULT, result.type)
                    assertArrayEquals(byteArrayOf(1), result.data)
                }
            }
            host.get(6, TimeUnit.SECONDS)
        }
    }

    @Test
    fun aDifferentCodeNeverAuthenticates() {
        val hostCode = ByteArray(16) { 1 }
        val wrongCode = ByteArray(16) { 2 }
        withPeer { server, client ->
            val host = server.submit<Boolean> {
                client.accept().use { socket ->
                    runCatching { AssistLink.open(socket, hostCode, host = true).close() }.isSuccess
                }
            }
            Socket(InetAddress.getLoopbackAddress(), client.localPort).use { socket ->
                assertFalse(runCatching { AssistLink.open(socket, wrongCode, host = false).close() }.isSuccess)
            }
            assertFalse(host.get(6, TimeUnit.SECONDS))
        }
    }

    @Test
    fun remoteInvitesOnlyAcceptNumericGlobalUnicastV6() {
        assertEquals(InetAddress.getByName("2001:db8::42"), AssistLink.peerAddress("2001:db8::42"))
        for (address in listOf("localhost", "127.0.0.1", "::1", "fe80::1", "fd00::1", "ff02::1", "::ffff:127.0.0.1")) {
            assertFalse(runCatching { AssistLink.peerAddress(address) }.isSuccess)
        }
    }

    private fun withPeer(action: (java.util.concurrent.ExecutorService, ServerSocket) -> Unit) {
        val executor = Executors.newSingleThreadExecutor()
        try {
            ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { server -> action(executor, server) }
        } finally {
            executor.shutdownNow()
        }
    }
}
