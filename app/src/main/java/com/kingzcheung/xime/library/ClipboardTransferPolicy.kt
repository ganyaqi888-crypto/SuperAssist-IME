package com.kingzcheung.xime.library
internal object ClipboardTransferPolicy {
 fun allowed(sync:Boolean,incognito:Boolean,password:Boolean,search:Boolean)=sync&&!incognito&&!password&&!search
 fun cloudMaintenance(records:List<LibraryRecord>,days:Int,offline:Set<String>,now:Long):Boolean =
  days in listOf(1,7,30,90) && records.any{it.kind!="category"&&it.time>0&&it.time<now-days*86400000L&&it.hash !in offline}
}
