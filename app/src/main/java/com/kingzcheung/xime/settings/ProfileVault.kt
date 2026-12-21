package com.kingzcheung.xime.settings

import android.content.Context
import android.util.AtomicFile
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.CloudBackups
import com.kingzcheung.xime.cloud.CloudProvider
import com.kingzcheung.xime.cloud.CloudSelection
import com.kingzcheung.xime.plugin.SecureValueCipher
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import java.util.zip.ZipEntry
import java.util.zip.ZipInputStream
import java.util.zip.ZipOutputStream
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/** Cloud profiles use a separate key per destination. No shared secret is placed in the ZIP. */
internal object ProfileVault {
    private const val ENTRY = "cyime-private-v1.bin"
    private const val LIMIT = 128 * 1024 * 1024
    private val random = SecureRandom()
    private fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }
    fun format(key: ByteArray) = hex(key).uppercase().chunked(4).joinToString("-")
    fun parse(code: String): ByteArray {
        val raw = code.filterNot { it.isWhitespace() || it == '-' }
        require(raw.matches(Regex("[0-9a-fA-F]{32}"))) { "请输入旧手机显示的完整换机码" }
        return raw.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    }
    private fun derive(key: ByteArray, label: String) = Mac.getInstance("HmacSHA256").run {
        init(SecretKeySpec(key, "HmacSHA256"))
        doFinal(("CyIME/private/v1/" + label).toByteArray())
    }
    private fun destination(c: Context) = hex(MessageDigest.getInstance("SHA-256")
        .digest(CloudBackups.destination(c).toByteArray()))
    private fun file(c: Context, name: String) = File(c.noBackupFilesDir, "profile-vault-" + name)
    private fun read(f: File): ByteArray? {
        val a = AtomicFile(f)
        if (!f.exists() && !File(f.path + ".bak").exists()) return null
        return parse(SecureValueCipher.decrypt(a.readFully().decodeToString()) ?: error("请解锁手机后重试"))
    }
    private fun save(f: File, key: ByteArray) {
        val data = SecureValueCipher.encrypt(format(key)).toByteArray()
        val a = AtomicFile(f)
        val stream = a.startWrite()
        try { stream.write(data); a.finishWrite(stream) }
        catch (e: Exception) { a.failWrite(stream); throw e }
        check(read(f)?.contentEquals(key) == true) { "本机保存换机密钥失败" }
    }
    private fun paired(c: Context, dest: String): ByteArray? {
        if (CloudSelection.selected(c) != CloudProvider.BAIDU || !BaiduAccount.configured(c)) return null
        val f = File(c.noBackupFilesDir, "lan-pair.json")
        if (!f.isFile || f.length() !in 1L..8192L) return null
        return runCatching {
            val p = JSONObject(f.readText())
            require(p.getInt("v") == 1 && p.getString("account") == BaiduAccount.identityCheck(c))
            require(p.getJSONArray("peers").length() in 1..8 && p.getLong("since") > 0)
            val group = Base64.getDecoder().decode(p.getString("key"))
            require(group.size == 32)
            try { derive(group, "paired-" + dest).copyOf(16) } finally { group.fill(0) }
        }.getOrNull()
    }
    @Synchronized fun enabled(c: Context) = runCatching {
        val f = file(c, destination(c))
        f.exists() || File(f.path + ".bak").exists()
    }.getOrDefault(false)
    @Synchronized fun enable(c: Context): ByteArray {
        check(CloudBackups.configured(c)) { "请先连接网盘" }
        val dest = destination(c)
        val f = file(c, dest)
        return read(f) ?: (paired(c, dest) ?: ByteArray(16).also(random::nextBytes)).also { save(f, it) }
    }
    @Synchronized fun active(c: Context): ByteArray? = read(file(c, destination(c)))
    @Synchronized fun local(c: Context): ByteArray {
        val f = file(c, "local")
        return read(f) ?: ByteArray(16).also(random::nextBytes).also { save(f, it) }
    }
    @Synchronized fun restoreKey(c: Context, input: String): ByteArray {
        val dest = destination(c)
        return if (input.isNotBlank()) parse(input) else read(file(c, dest)) ?: paired(c, dest)
            ?: throw CodeNeeded()
    }
    @Synchronized fun remember(c: Context, key: ByteArray) = save(file(c, destination(c)), key)
    class CodeNeeded : IllegalArgumentException("请在旧手机点「查看换机码」，在新手机输入一次。没有更改本机设置。")
    fun syncKey(c: Context, purpose: String): ByteArray =
        derive(requireNotNull(active(c)) { "请先启用加密换机" }, "settings-sync/" + purpose).copyOf(16)
    fun fingerprint(bytes: ByteArray, key: ByteArray?) = PersonalSettingsFingerprint.of(bytes).let {
        if (key == null) it else hex(derive(key, "content-" + it))
    }
    private fun cipher(mode: Int, key: ByteArray, iv: ByteArray, local: Boolean): Cipher {
        require(key.size == 16)
        return Cipher.getInstance("AES/GCM/NoPadding").apply {
            init(mode, SecretKeySpec(derive(key, if (local) "undo" else "cloud"), "AES"), GCMParameterSpec(128, iv))
            updateAAD(ENTRY.toByteArray())
        }
    }
    fun seal(plain: ByteArray, key: ByteArray, local: Boolean = false): ByteArray {
        require(plain.size in 1..(LIMIT - 1024)) { "加密备份过大" }
        val iv = ByteArray(12).also(random::nextBytes)
        val out = ByteArrayOutputStream()
        ZipOutputStream(out).use { zip ->
            zip.setLevel(0)
            zip.putNextEntry(ZipEntry(ENTRY))
            zip.write(iv)
            zip.write(cipher(Cipher.ENCRYPT_MODE, key, iv, local).doFinal(plain))
            zip.closeEntry()
        }
        return out.toByteArray().also { require(it.size <= LIMIT) { "加密备份过大" } }
    }
    fun locked(bytes: ByteArray) = ZipInputStream(bytes.inputStream()).use { it.nextEntry?.name == ENTRY }
    fun open(bytes: ByteArray, key: ByteArray, local: Boolean = false): ByteArray {
        require(bytes.size <= LIMIT)
        val data = ZipInputStream(bytes.inputStream()).use { zip ->
            require(zip.nextEntry?.name == ENTRY)
            val out = ByteArrayOutputStream()
            val buf = ByteArray(8192)
            while (true) {
                val n = zip.read(buf)
                if (n < 0) break
                require(out.size() + n <= bytes.size)
                out.write(buf, 0, n)
            }
            require(zip.nextEntry == null)
            out.toByteArray()
        }
        require(data.size > 28)
        return try {
            cipher(Cipher.DECRYPT_MODE, key, data.copyOf(12), local).doFinal(data, 12, data.size - 12)
        } catch (_: java.security.GeneralSecurityException) {
            if (local) error("本机恢复点校验失败")
            throw CodeNeeded()
        }
    }
}
