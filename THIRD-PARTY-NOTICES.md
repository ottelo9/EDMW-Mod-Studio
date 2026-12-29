# Third-party software notices

EDMW Mod Studio v1.6.2 includes the following third-party components for direct WebRTC gameplay, and DXVK for the optional Vulkan graphics. Their licenses remain with their respective authors.

| Component | Version / use | License and project |
|---|---|---|
| DataChannelDotnet | 1.3.1 managed .NET WebRTC wrapper | MIT; [NuGet package](https://www.nuget.org/packages/DataChannelDotnet/1.3.1), [source project](https://github.com/ZetrocDev/DataChannelDotnet) |
| libdatachannel | Native WebRTC data channel runtime in `datachannel.dll` | MPL 2.0; [project and license](https://github.com/paullouisageneau/libdatachannel) |
| libjuice | ICE/STUN implementation used by libdatachannel | MPL 2.0; [project and license](https://github.com/paullouisageneau/libjuice) |
| usrsctp | SCTP transport used by libdatachannel | BSD 3-Clause; [project and license](https://github.com/sctplab/usrsctp/blob/master/LICENSE.md) |
| libsrtp | SRTP support included by the native runtime | BSD 3-Clause; [project and license](https://github.com/cisco/libsrtp/blob/main/LICENSE) |
| plog | Native logging library included by the runtime | MIT; [project and license](https://github.com/SergiusTheBest/plog) |
| OpenSSL | Native `libcrypto-3` and `libssl-3` runtime libraries | Apache 2.0; [project and license](https://github.com/openssl/openssl/blob/master/LICENSE.txt) |
| DXVK | 3.2.1, unmodified 32-bit `d3d8.dll` and `d3d9.dll` | zlib; [project](https://github.com/doitsujin/dxvk), license below |

dgVoodoo2 by Dege is not included. When its setting is turned on, Mod Studio downloads the unmodified official package from its [GitHub releases](https://github.com/dege-diosg/dgVoodoo2/releases); its [terms](http://dege.fw.hu/dgVoodoo2/ReadmeGeneral/) apply.

The DataChannelDotnet package metadata identifies its source repository commit as `c4d8a94a083cd2acffe253762afcecb72c079210`. Its NuGet package provides Windows x86 and x64 native runtime binaries. The package contains the managed assembly and native binaries, but not the native source trees. The linked upstream projects provide their license texts; the package metadata is the source reference for the wrapper build.

The application source in this repository does not modify these third-party components. This notice is provided with the source and Windows distribution; consult each linked license for its terms.

## DXVK license

```text
Copyright (c) 2017 Philip Rebohle
Copyright (c) 2019 Joshua Ashton
Copyright (c) 2019 Robin Kertels
Copyright (c) 2023 Jeffrey Ellison

zlib/libpng license

This software is provided 'as-is', without any express or implied
warranty. In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

- The origin of this software must not be misrepresented; you must not
  claim that you wrote the original software. If you use this software
  in a product, an acknowledgment in the product documentation would be
  appreciated but is not required.

- Altered source versions must be plainly marked as such, and must not
  be misrepresented as being the original software.

- This notice may not be removed or altered from any source distribution.
```
