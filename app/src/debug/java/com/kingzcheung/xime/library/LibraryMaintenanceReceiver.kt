package com.kingzcheung.xime.library

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.kingzcheung.xime.BuildConfig
import com.kingzcheung.xime.settings.BackupManager
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.webdav.WebDav
import kotlinx.coroutines.*
import org.json.JSONObject
import java.io.File

/** Shell-only maintenance for this debug installation. Never accepts a path or credential via broadcast. */
class LibraryMaintenanceReceiver: BroadcastReceiver() {
    override fun onReceive(context:Context,intent:Intent) {
        if(!BuildConfig.DEBUG) return
        val pending=goAsync(); val app=context.applicationContext
        CoroutineScope(Dispatchers.IO).launch {
            try {
                val dir=File(app.filesDir,"library-maintenance").apply{mkdirs()}
                val store=LibraryStore.get(app)
                val result=when(intent.getStringExtra("op")) {
                    "auto_enable" -> {com.kingzcheung.xime.settings.AutomaticSettingsBackup.setEnabled(app,true);"automatic settings backup enabled"}
                    "auto_status" -> {com.kingzcheung.xime.settings.AutomaticSettingsBackup.status.value.toString()}
                    "auto_verify" -> {
                        val state=JSONObject(File(app.noBackupFilesDir,"automatic-settings-backup.json").readText())
                        val bytes=com.kingzcheung.xime.webdav.WebDavBackup.download(app,state.getString("remoteName"))
                        File(dir,"automatic-verified.zip").writeBytes(bytes)
                        "automatic backup downloaded for verification"
                    }
                    "reset_test_height" -> {SettingsPreferences.getPrefsPublic(app).edit().remove("library_preview_height_dp").remove("library_preview_height_landscape_dp").commit();"library test height reset"}
                    "theme_light" -> {SettingsPreferences.getPrefsPublic(app).edit().putInt("dark_mode",0).commit();"light theme selected"}
                    "theme_dark" -> {SettingsPreferences.getPrefsPublic(app).edit().putInt("dark_mode",1).commit();"dark theme selected"}
                    "theme_system" -> {SettingsPreferences.getPrefsPublic(app).edit().putInt("dark_mode",2).commit();"system theme selected"}

                    "backup" -> {File(dir,"before-migration.zip").writeBytes(BackupManager.archiveBytes(app,true,false));"backup saved"}
                    "profile_export" -> {File(dir,"profile.zip").writeBytes(com.kingzcheung.xime.settings.PersonalSettingsBackup.archive(app));"personal settings exported"}
                    "profile_restore" -> {com.kingzcheung.xime.settings.PersonalSettingsBackup.restore(app,File(dir,"profile-restore.zip").readBytes());"personal settings restored; rollback retained"}
                    "profile_cloud" -> {val name=com.kingzcheung.xime.settings.PersonalSettingsBackup.upload(app);"personal settings uploaded and verified: $name"}
                    "profile_latest" -> {
                        val latest=com.kingzcheung.xime.settings.PersonalSettingsBackup.list(app).firstOrNull()?:error("no personal settings backup")
                        File(dir,"profile-latest.zip").writeBytes(com.kingzcheung.xime.webdav.WebDavBackup.download(app,latest.name))
                        "latest personal settings downloaded: ${latest.name}"
                    }
                    "restore" -> {
                        val archive=File(dir,"restore.zip");require(archive.length() in 1..(256L*1024*1024))
                        BackupManager.importBackup(app,archive.readBytes()).getOrThrow()
                        // Preserve the learning feature explicitly requested for this build.
                        SettingsPreferences.getPrefsPublic(app).edit().putBoolean("english_learning_enabled",true)
                            .putString("candidate_comment_mode","SHOW").putString("candidate_comment_content","BOTH").apply()
                        "settings restored; learning retained"
                    }
                    "configure" -> {
                        val file=File(dir,"webdav.json")
                        try {
                            val j=JSONObject(file.readText());val c=WebDav.Config(j.getString("url"),j.getString("user"),j.getString("password"),j.optString("folder","CyIME"))
                            require(c.url.startsWith("https://"));WebDav.save(app,c)
                            store.prefs.edit().putBoolean("sync",true).apply();"cloud credentials saved securely"
                        } finally {file.delete()}
                    }
                    "sync" -> {LibrarySync.sync(store);store.status.value}
                    "export_cloud_for_migration" -> {
                        val c=WebDav.config(app);require(c.password.isNotBlank())
                        File(dir,"cloud-transfer.json").writeText(JSONObject().put("url",c.url).put("user",c.user).put("password",c.password).put("folder",c.folder).toString())
                        "private transfer prepared"
                    }
                    "cloud_backup" -> {
                        val name=com.kingzcheung.xime.webdav.WebDavBackup.upload(app,true,false)
                        val downloaded=com.kingzcheung.xime.webdav.WebDavBackup.download(app,name)
                        File(dir,"verified-cloud-backup.zip").writeBytes(downloaded)
                        "backup uploaded and downloaded successfully: $name"
                    }
                    "pin_library" -> {
                        val old=SettingsPreferences.getToolbarButtons(app)
                        if("library" !in old) SettingsPreferences.setToolbarButtons(app,listOf("library")+old)
                        "library shortcut added"
                    }
                    "verify_fixture" -> {
                        val cats=store.heads.value.filter{it.kind=="category"&&it.title=="CyIME 功能验收资料"&&!it.deleted}.map{it.id}.toSet()
                        val items=store.heads.value.filter{!it.deleted&&it.category in cats}
                        check(items.map{it.kind}.toSet()==setOf("text","image","file","video"))
                        for(r in items.filter{it.hash.isNotEmpty()}) {
                            val f=LibrarySync.fetch(store,r)
                            val digest=java.security.MessageDigest.getInstance("SHA-256")
                            f.inputStream().use { stream->val buf=ByteArray(65536);while(true){val n=stream.read(buf);if(n<0)break;digest.update(buf,0,n)} }
                            check(digest.digest().joinToString(""){"%02x".format(it)}==r.hash)
                            val uri=androidx.core.content.FileProvider.getUriForFile(app,"${app.packageName}.library_files",f,r.filename)
                            check(app.contentResolver.getType(uri)==r.mime)
                            app.contentResolver.openInputStream(uri)!!.use{check(it.read()>=0)}
                        }
                        "4 types verified; attachment SHA256, MIME and content URI passed"
                    }
                    "edit_fixture" -> {
                        val cats=store.heads.value.filter{it.kind=="category"&&it.title=="CyIME 功能验收资料"&&!it.deleted}.map{it.id}.toSet()
                        val r=store.heads.value.single{!it.deleted&&it.category in cats&&it.kind=="text"}
                        store.save(r.kind,"小米修改同步验证",r.category,"您好，您的资料已经准备好了，请您查收。",r)
                        "fixture edited"
                    }
                    "verify_fixture_edit" -> {
                        check(store.heads.value.any{!it.deleted&&it.title=="小米修改同步验证"&&it.text=="您好，您的资料已经准备好了，请您查收。"})
                        "reverse edit received"
                    }
                    "clear_fixture_video" -> {
                        val cats=store.heads.value.filter{it.kind=="category"&&it.title=="CyIME 功能验收资料"&&!it.deleted}.map{it.id}.toSet()
                        val r=store.heads.value.single{!it.deleted&&it.category in cats&&it.kind=="video"}
                        check(store.isUploaded(r));store.file(r)?.delete();LibraryPreview.file(store,r).delete()
                        "test video local copy cleared"
                    }
                    "verify_remote_cover" -> {
                        val cats=store.heads.value.filter{it.kind=="category"&&it.title=="CyIME 功能验收资料"&&!it.deleted}.map{it.id}.toSet()
                        val r=store.heads.value.single{!it.deleted&&it.category in cats&&it.kind=="video"}
                        check(store.file(r)==null&&LibraryPreview.local(store,r)!=null)
                        "cloud video cover available without downloading video"
                    }
                    "state" -> "items=${store.heads.value.count{!it.deleted&&it.kind!="category"}}; pending=${store.pending().size}; configured=${WebDav.isConfigured(app)}; status=${store.status.value}"
                    "seed" -> {
                        val file=File(dir,"fixture.json"); val j=JSONObject(file.readText())
                        val category=store.save("category",j.getString("category"),"")
                        store.save("text","测试文字回复",category.id,j.getString("text"))
                        val names=j.getJSONArray("files")
                        for(i in 0 until names.length()) {
                            val name=names.getString(i);require(name.matches(Regex("[A-Za-z0-9._-]+")))
                            val source=File(dir,name)
                            val uri=androidx.core.content.FileProvider.getUriForFile(app,"${app.packageName}.fileprovider",source)
                            store.import(uri,category.id)
                        };"fixture saved"
                    }
                    "remove_fixture" -> {
                        val cats=store.heads.value.filter{it.kind=="category"&&it.title=="CyIME 功能验收资料"&&!it.deleted}.map{it.id}.toSet()
                        store.heads.value.filter{!it.deleted&&(it.category in cats||it.id in cats)}.forEach {store.save(it.kind,it.title,it.category,it.text,it,true)}
                        "fixture removed"
                    }
                    else -> "unknown operation"
                }
                File(dir,"result.txt").writeText(result)
                pending.resultData=result
            } catch(e:Exception) {
                val error="failed: ${e.javaClass.simpleName}: ${e.message}"
                File(app.filesDir,"library-maintenance/result.txt").writeText(error)
                pending.resultData=error
            }
            finally {pending.finish()}
        }
    }
}
