package com.umut.yeelight

import org.junit.Assert.assertEquals
import org.junit.Test

class ConnectingTextTest {
    @Test
    fun tryingLastIpShowsAddress() {
        assertEquals("Son IP deneniyor (192.168.1.27)…", connectingText(ConnectPhase.TryingIp("192.168.1.27")))
    }

    @Test
    fun scanningIsDistinct() {
        assertEquals("Ağ taranıyor…", connectingText(ConnectPhase.Scanning))
    }

    @Test
    fun noPhaseIsGeneric() {
        assertEquals("Bağlanıyor…", connectingText(null))
    }
}
