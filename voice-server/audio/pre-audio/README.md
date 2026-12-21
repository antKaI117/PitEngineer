# Pre-audio fillers

Place short local WAV files in the app data folder's `pre-audio` directory (the app fills these paths automatically) and select or edit them in the app's **PRE-AUDIO FILLERS** section:

- `ok.wav`: a short acknowledgement such as “OK”.
- `checking.wav`: a short acknowledgement such as “We are checking”.
- `copy-checking.wav`: a short acknowledgement such as “Copy. We are checking”.

When local TTS or the dual-PC Voice Server has not produced audio after the configured delay (default: 1000 ms), the app plays one of these files before the real reply. Missing or invalid files are skipped safely.

When running from the repository, the default folder is `.local-data\pre-audio` (or the folder selected by `RACE_ENGINEER_DATA_DIR`). This source folder documents the expected files. Use mono PCM WAV files for predictable playback. Keep them short (normally under two seconds) so they do not delay the engineer's answer.
