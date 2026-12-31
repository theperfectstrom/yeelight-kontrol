package com.umut.yeelight

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class FirstAnsweringTest {
    private val tried = mutableListOf<String>()

    private fun search(addresses: List<String>, answersAtAttempt: Int): String? = runBlocking {
        firstAnswering(addresses, rounds = 2, retryDelayMs = 0) { ip ->
            tried += ip
            ip.takeIf { tried.size == answersAtAttempt }
        }
    }

    @Test
    fun stopsAtFirstAnswer() {
        assertEquals("a", search(listOf("a", "b"), answersAtAttempt = 1))
        assertEquals(listOf("a"), tried)
    }

    @Test
    fun retriesLastIpAfterSilence() {
        assertEquals("a", search(listOf("a"), answersAtAttempt = 2))
        assertEquals(listOf("a", "a"), tried)
    }

    @Test
    fun givesUpAfterAllRounds() {
        assertNull(search(listOf("a", "b"), answersAtAttempt = 0))
        assertEquals(listOf("a", "b", "a", "b"), tried)
    }
}
