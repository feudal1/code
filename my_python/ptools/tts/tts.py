import tempfile
from ctypes import create_unicode_buffer, windll, wintypes
import os
import sys





import tempfile
from ctypes import create_unicode_buffer, windll, wintypes
import os
import sys
import asyncio

def play_audio_file(temp_path: str) -> None:
    """Windows MCI 播放本地 mp3/wav。"""
    if sys.platform != "win32":
        print("TTS仅支持Windows系统")
        return

    _get_short_path_name_w = windll.kernel32.GetShortPathNameW
    _get_short_path_name_w.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD]
    _get_short_path_name_w.restype = wintypes.DWORD

    def get_short_path_name(long_name: str) -> str:
        output_buf_size = 0
        while True:
            output_buf = create_unicode_buffer(output_buf_size)
            needed = _get_short_path_name_w(long_name, output_buf, output_buf_size)
            if output_buf_size >= needed:
                return output_buf.value
            output_buf_size = needed

    mci_send_string_w = windll.winmm.mciSendStringW

    def mci_send(msg: str) -> None:
        result = mci_send_string_w(msg, 0, 0, 0)
        if result != 0:
            print(f"MCI错误 {result}: {msg}")

    short = get_short_path_name(temp_path)
    ext = os.path.splitext(temp_path)[1].lower()
    media_type = "waveaudio" if ext == ".wav" else "MPEGVideo"
    alias = "theAudio"
    mci_send("Close All")
    mci_send(f'Open "{short}" Type {media_type} Alias {alias}')
    mci_send(f"Play {alias} Wait")
    mci_send(f"Close {alias}")


def play_mp3_bytes(temp_path: str) -> None:
    """使用 Windows MCI 播放本地 MP3 文件。"""
    play_audio_file(temp_path)


def speak_text(
    text: str,
    voice: str = "zh-CN-XiaoxiaoNeural",
    *,
    rate: str | None = None,
    pitch: str | None = None,
):
    """使用 edge-tts 合成并播放语音（同步版本）。"""
    if not text or text.isspace():
        return

    if sys.platform != "win32":
        print("TTS仅支持Windows系统")
        return

    temp_path = ""
    try:
        import edge_tts

        with tempfile.NamedTemporaryFile(suffix=".mp3", delete=False) as temp_file:
            temp_path = temp_file.name

        kwargs: dict[str, str] = {}
        if rate:
            kwargs["rate"] = rate
        if pitch:
            kwargs["pitch"] = pitch
        communicate = edge_tts.Communicate(text, voice, **kwargs)
        asyncio.run(communicate.save(temp_path))
        play_mp3_bytes(temp_path)
    except Exception as e:
        print(f"TTS播放失败: {e}")
    finally:
        if temp_path:
            try:
                os.unlink(temp_path)
            except OSError:
                pass