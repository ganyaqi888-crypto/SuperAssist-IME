package com.kingzcheung.xime.cloud

import org.junit.Assert.*
import org.junit.Test

class CloudProviderTest {
    @Test fun legacyAndUnknownValuesNeverEnableNutstore() {
        for (value in listOf(null, "", "true", "jianguoyun", "BAIDU", "unrecognized"))
            assertEquals(CloudProvider.NONE, CloudProvider.parse(value))
    }
    @Test fun choosingBaiduDoesNotChooseFallback() {
        assertEquals(CloudProvider.BAIDU, CloudProvider.parse("baidu"))
        assertNotEquals(CloudProvider.WEBDAV, CloudProvider.parse("baidu"))
        assertEquals(CloudProvider.WEBDAV, CloudProvider.parse("webdav"))
    }
}
