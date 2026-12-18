package com.resonance.player.data

import android.content.ContentUris
import android.content.Context
import android.provider.MediaStore

/** Музыка на телефоне — из медиатеки Android */
fun readLibrary(context: Context): List<Song> {
    val columns = arrayOf(
        MediaStore.Audio.Media._ID, MediaStore.Audio.Media.TITLE, MediaStore.Audio.Media.ARTIST,
        MediaStore.Audio.Media.DURATION, MediaStore.Audio.Media.MIME_TYPE, MediaStore.Audio.Media.ALBUM,
        MediaStore.Audio.Media.DATA,
    )
    val songs = mutableListOf<Song>()
    context.contentResolver.query(
        MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, columns,
        "${MediaStore.Audio.Media.IS_MUSIC} != 0", null,
        "${MediaStore.Audio.Media.ARTIST}, ${MediaStore.Audio.Media.ALBUM}, ${MediaStore.Audio.Media.TITLE}",
    )?.use { c ->
        while (c.moveToNext()) {
            val id = c.getLong(0)
            val artist = c.getString(2).orEmpty()
            val uri = ContentUris.withAppendedId(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, id).toString()
            songs += Song(
                key = id.toString(),
                title = c.getString(1).orEmpty(),
                artist = if (artist == MediaStore.UNKNOWN_STRING) "Неизвестный исполнитель" else artist,
                album = c.getString(5).orEmpty(),
                duration = c.getLong(3) / 1000.0,
                uri = uri,
                cover = uri,
                mime = c.getString(4) ?: "audio/mpeg",
                folder = c.getString(6).orEmpty().substringBeforeLast('/', ""),
            )
        }
    }
    return songs
}
