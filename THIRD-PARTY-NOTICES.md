# Third-party notices

This project's own code is licensed under the GNU General Public License v3.0 (see `LICENSE`). The released exe also bundles the following open-source components, which keep their own licenses. Each is under the MIT License, reproduced once at the end of this file.

| Component | Copyright | License |
|---|---|---|
| [WPF UI](https://github.com/lepoco/wpfui) | Copyright (c) 2021-2025 Leszek Pomianowski and WPF UI Contributors | MIT |
| [MQTTnet](https://github.com/dotnet/MQTTnet) | Copyright (c) .NET Foundation and Contributors | MIT |
| [.NET runtime, WPF and Windows Forms](https://github.com/dotnet) (including System.Security.Cryptography.ProtectedData) | Copyright (c) .NET Foundation and Contributors / Microsoft Corporation | MIT |

## LG webOS registration manifest

`src/DisplayDeck/Integrations/TvPower.cs` contains the client registration message (LG's signed remote-app manifest) that LG webOS TVs expect before accepting commands. It is taken from [aiowebostv](https://github.com/home-assistant-libs/aiowebostv) (`handshake.py`), Copyright the aiowebostv authors, licensed under the [Apache License, Version 2.0](https://www.apache.org/licenses/LICENSE-2.0). It is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.

## Virtual Display Driver (downloaded on request, not bundled)

**Settings › Virtual display › Install** downloads the signed driver-only package of [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) from that project's GitHub releases and installs it. The driver is not part of DisplayDeck's download. It is Copyright (c) 2024 Virtual Display (MikeTheTech and contributors) and licensed under the MIT License, reproduced below.

## MIT License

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
