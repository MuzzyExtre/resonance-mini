package com.resonance.player.player

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.widget.RemoteViews
import com.resonance.player.MainActivity
import com.resonance.player.R
import com.resonance.player.ResonanceApp
import com.resonance.player.ui.Covers
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Виджет на рабочий стол: обложка, название и кнопки */
class PlayerWidget : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) = update(context)

    override fun onReceive(context: Context, intent: Intent) {
        val app = context.applicationContext as ResonanceApp
        when (intent.action) {
            TOGGLE -> app.toggle()
            NEXT -> app.next()
            PREVIOUS -> app.previous()
            else -> super.onReceive(context, intent)
        }
    }

    companion object {
        private const val TOGGLE = "com.resonance.player.TOGGLE"
        private const val NEXT = "com.resonance.player.NEXT"
        private const val PREVIOUS = "com.resonance.player.PREVIOUS"

        fun update(context: Context) {
            val app = context.applicationContext as ResonanceApp
            val manager = AppWidgetManager.getInstance(app) ?: return
            val widget = ComponentName(app, PlayerWidget::class.java)
            if (manager.getAppWidgetIds(widget).isEmpty()) return
            app.scope.launch {
                val state = app.snapshot()
                val url = app.playback.current.value?.coverUrl(200).orEmpty()
                val cover = if (url.isEmpty()) null else withContext(Dispatchers.IO) { Covers.load(app, url, 200) }
                // пока грузили обложку, трек мог смениться — тогда нарисует следующий вызов
                if (app.snapshot().trackId == state.trackId) {
                    manager.updateAppWidget(widget, views(app, state.title, state.artist, app.player.isPlaying, cover))
                }
            }
        }

        private fun views(context: Context, title: String, artist: String, playing: Boolean, cover: Bitmap?) =
            RemoteViews(context.packageName, R.layout.widget).apply {
                setTextViewText(R.id.title, title.ifEmpty { "Resonance" })
                setTextViewText(R.id.artist, artist.ifEmpty { "Ничего не играет" })
                setImageViewResource(R.id.play, if (playing) R.drawable.ic_pause else R.drawable.ic_play)
                setContentDescription(R.id.play, if (playing) "Пауза" else "Играть")
                if (cover != null) {
                    setImageViewBitmap(R.id.cover, Bitmap.createScaledBitmap(cover, 200, 200, true))
                } else {
                    setImageViewResource(R.id.cover, R.mipmap.ic_launcher)
                }
                setOnClickPendingIntent(R.id.play, button(context, TOGGLE))
                setOnClickPendingIntent(R.id.next, button(context, NEXT))
                setOnClickPendingIntent(R.id.previous, button(context, PREVIOUS))
                setOnClickPendingIntent(
                    R.id.root,
                    PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE),
                )
            }

        private fun button(context: Context, action: String) = PendingIntent.getBroadcast(
            context, 0, Intent(context, PlayerWidget::class.java).setAction(action), PendingIntent.FLAG_IMMUTABLE,
        )
    }
}
