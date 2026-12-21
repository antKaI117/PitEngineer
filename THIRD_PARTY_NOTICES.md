# Third-party notices

## Optional MOSS-TTS-Nano ONNX voice

`voice-server/setup-moss.py` downloads the official CPU inference source
`ort_cpu_runtime.py` and its Apache-2.0 LICENSE from
https://github.com/OpenMOSS/MOSS-TTS-Nano at revision
`8b7bcc9341b3b4ef3a3a58ba1338a7d85ff133eb`.
The source is unmodified and stored with its license under the ignored model directory.
The aligned Chinese worker additionally imports the separately installed official
`onnx_tts_runtime.py` and text-normalization modules and uses its `assets/audio/zh_1.wav`
reference. That installation/environment remains external to this repository;
distribution must separately include its upstream licenses and dependency notices.
The optional model repositories are:

- https://huggingface.co/OpenMOSS-Team/MOSS-TTS-Nano-100M-ONNX
  (`f52645cb467506d8e18e746ddd59482685b74e58`)
- https://huggingface.co/OpenMOSS-Team/MOSS-Audio-Tokenizer-Nano-ONNX
  (`ceff0d0749bfb3fa2d61149794ec6feef0d1e1ae`)

Model metadata declares Apache-2.0. Redistribution must retain the upstream
licenses/notices alongside the downloaded assets. Weights are not committed here.

## Obfuscar protected candidates

Protected local candidates use Obfuscar.GlobalTool 2.2.50 (MIT) as a build-time
tool. Only the generated string-hiding helpers are included in our transformed
assemblies; the build tool is not installed with the App. The full notice is in
`OBFUSCAR_LICENSE.txt` beside the protected App. This entry does not change the
licences of the App, voice engines or model files. Earlier unprotected builds do
not contain these helpers.

## CrewChiefV4 track landmark data

The normalized iRacing landmark dataset in `src/RaceEngineer.Core/Data/iracing-track-landmarks.json`
is derived from CrewChiefV4 `trackLandmarksData.json` at revision
`150c8107ad03af621afec83712e96109cf2a3a93`.

Source: https://gitlab.com/mr_belowski/CrewChiefV4

MIT License

Copyright (c) 2019-2024 Britton IT Ltd

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
