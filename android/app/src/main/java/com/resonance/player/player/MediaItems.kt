package com.resonance.player.player

import android.net.Uri
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata

/** Так помечаем треки, которые играют с другого устройства */
const val REMOTE_PREFIX = "remote:"

fun mediaItem(id: String, uri: String, title: String, artist: String, artUri: String?): MediaItem =
    MediaItem.Builder()
        .setMediaId(id)
        .setUri(uri)
        .setMediaMetadata(
            MediaMetadata.Builder().setTitle(title).setArtist(artist).setArtworkUri(artUri?.let(Uri::parse)).build()
        )
        .build()
