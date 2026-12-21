package com.kingzcheung.xime.library
import org.junit.Assert.*
import org.junit.Test
class LibraryNetworkResumeTest {
    @Test fun startingOfflineWakesOnFirstValidatedNetwork() { val p=LibraryNetworkResume(); p.startOffline(); assertFalse(p.ready); assertTrue(p.capabilities("cellular",true)); assertFalse(p.capabilities("cellular",true)) }
    @Test fun offlineStartupDoesNotOverwriteObservedNetwork() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); p.startOffline(); assertTrue(p.ready); assertFalse(p.capabilities("wifi",true)) }
    @Test fun initialConnectionDoesNotCancelInitialUpload() { val p=LibraryNetworkResume(); assertFalse(p.capabilities("wifi",true)); assertTrue(p.ready) }
    @Test fun wifiToCellularWakesWithoutRequiringUnmeteredNetwork() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); assertTrue(p.capabilities("cellular",true)); assertTrue(p.ready) }
    @Test fun repeatedCapabilitiesDoNotRestartTransfers() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); repeat(20){assertFalse(p.capabilities("wifi",true))} }
    @Test fun offlineToOnlineWakesOnce() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); assertTrue(p.lost("wifi")); assertFalse(p.ready); assertTrue(p.capabilities("cellular",true)); assertFalse(p.capabilities("cellular",true)) }
    @Test fun obsoleteLostEventDoesNotCancelNewConnection() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); p.capabilities("cellular",true); assertFalse(p.lost("wifi")); assertTrue(p.ready) }
    @Test fun captivePortalWaitsForValidation() { val p=LibraryNetworkResume(); p.capabilities("wifi",true); assertFalse(p.capabilities("new-wifi",false)); assertFalse(p.ready); assertTrue(p.capabilities("new-wifi",true)) }
}
