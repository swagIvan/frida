import asyncio
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parent / "media-lib"))
from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionManager as Manager
from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionPlaybackStatus as Status

async def main(action):
    manager = await Manager.request_async()
    session = manager.get_current_session()
    if session is None:
        return "absent"
    status = session.get_playback_info().playback_status
    if action == "status":
        return status.name
    if action == "pause":
        if status in (Status.PAUSED, Status.STOPPED):
            return "already"
        accepted = await session.try_pause_async()
    elif action == "play":
        if status == Status.PLAYING:
            return "already"
        accepted = await session.try_play_async()
    else:
        return "unknown"
    return "ok" if accepted else "unsupported"

print(asyncio.run(main(sys.argv[1])))
