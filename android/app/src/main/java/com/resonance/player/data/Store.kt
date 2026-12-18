package com.resonance.player.data

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

data class Playlist(val name: String, val songs: List<Song>)

/** Где остановились — чтобы продолжить после перезапуска */
data class Resume(val songs: List<Song>, val index: Int, val positionMs: Long)

/** Свои плейлисты, скачанное и место, где остановились. Всё в одной папке приложения. */
class Store(private val dir: File) {
    constructor(context: Context) : this(context.filesDir)

    private val listsFile = File(dir, "playlists.json")
    private val savedFile = File(dir, "downloads.json")
    private val resumeFile = File(dir, "resume.json")
    val downloadsDir = File(dir, "downloads")

    val playlists = MutableStateFlow(readLists())
    val downloads = MutableStateFlow(readSaved())

    fun download(ymId: String): File? = File(downloadsDir, "$ymId.mp3").takeIf { it.isFile }

    fun addDownload(song: Song) {
        downloads.value = downloads.value.filter { it.key != song.key } + song
        write(savedFile, downloads.value.toJson().toString())
    }

    fun removeDownload(song: Song) {
        File(downloadsDir, "${song.ymId}.mp3").delete()
        downloads.value = downloads.value.filter { it.key != song.key }
        write(savedFile, downloads.value.toJson().toString())
    }

    fun createPlaylist(name: String) {
        val clean = name.trim().take(80)
        if (clean.isEmpty() || playlists.value.any { it.name == clean }) return
        save(playlists.value + Playlist(clean, emptyList()))
    }

    fun deletePlaylist(name: String) = save(playlists.value.filter { it.name != name })

    fun addTo(name: String, song: Song) = save(
        playlists.value.map { if (it.name == name && it.songs.none { s -> s.key == song.key }) it.copy(songs = it.songs + song) else it }
    )

    fun removeFrom(name: String, song: Song) =
        save(playlists.value.map { if (it.name == name) it.copy(songs = it.songs.filter { s -> s.key != song.key }) else it })

    fun saveResume(resume: Resume) = write(
        resumeFile,
        JSONObject().put("songs", resume.songs.toJson()).put("index", resume.index).put("position", resume.positionMs).toString(),
    )

    fun resume(): Resume? = runCatching {
        val o = JSONObject(resumeFile.readText())
        val songs = songsFromJson(o.getJSONArray("songs"))
        if (songs.isEmpty()) null else Resume(songs, o.getInt("index").coerceIn(0, songs.size - 1), o.getLong("position"))
    }.getOrNull()

    private fun save(lists: List<Playlist>) {
        playlists.value = lists
        val a = JSONArray()
        lists.forEach { a.put(JSONObject().put("name", it.name).put("songs", it.songs.toJson())) }
        write(listsFile, a.toString())
    }

    private fun readLists(): List<Playlist> = runCatching {
        val a = JSONArray(listsFile.readText())
        List(a.length()) {
            val o = a.getJSONObject(it)
            Playlist(o.getString("name"), songsFromJson(o.getJSONArray("songs")))
        }
    }.getOrDefault(emptyList())

    private fun readSaved(): List<Song> =
        runCatching { songsFromJson(JSONArray(savedFile.readText())) }.getOrDefault(emptyList())
            .filter { File(downloadsDir, "${it.ymId}.mp3").isFile }

    /* сначала во временный файл: если приложение убьют посреди записи, плейлисты не пропадут */
    private fun write(file: File, text: String) {
        runCatching {
            val temp = File(file.path + ".new")
            temp.writeText(text)
            if (!temp.renameTo(file)) {
                file.delete()
                temp.renameTo(file)
            }
        }
    }
}
