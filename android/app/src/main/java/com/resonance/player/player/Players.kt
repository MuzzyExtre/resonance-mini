package com.resonance.player.player

import android.content.ComponentName
import android.content.Context
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.service.notification.NotificationListenerService
import androidx.core.app.NotificationManagerCompat

/**
 * Сами уведомления не читаем: Android показывает чужие плееры только тем,
 * кому пользователь дал доступ к уведомлениям, поэтому нужна эта пустая служба.
 */
class PlayersAccess : NotificationListenerService()

/** Spotify, YouTube Music, браузер и другие плееры на этом телефоне */
class Players(private val context: Context) {
    private val sessions = context.getSystemService(MediaSessionManager::class.java)
    private val access = ComponentName(context, PlayersAccess::class.java)

    val allowed: Boolean
        get() = context.packageName in NotificationManagerCompat.getEnabledListenerPackages(context)

    fun all(): List<MediaController> {
        if (!allowed) return emptyList()
        return runCatching { sessions.getActiveSessions(access) }.getOrDefault(emptyList())
            .filter { it.packageName != context.packageName }
            .distinctBy { it.packageName }
    }

    fun find(app: String): MediaController? = all().find { it.packageName == app }

    fun title(app: String): String = runCatching {
        val packages = context.packageManager
        packages.getApplicationLabel(packages.getApplicationInfo(app, 0)).toString()
    }.getOrDefault(app)
}
