# OneThermalCam (Thermal View)

A small, fast Android app for the FLIR One Pro thermal camera (USB-C), with a [Windows version](#windows) too. The Android app is written in plain Java with no native
libraries, so it runs on 64-bit-only phones where older third-party FLIR One apps no longer start.

![The 14 palettes, shown on a computer-generated test scene](docs/palettes.png)

*The palettes, shown on a computer-generated test scene.*

## Features

- Live thermal picture with 14 palettes
- Spot readings (tap to add or remove), plus hottest and coldest point markers
- Lock the temperature range so colours keep their meaning, or set it by hand
- Detail mode: outlines from the ordinary camera over the thermal picture, with a distance slider and automatic alignment
- Photos and videos (no sound), with an in-app gallery
- Turn off the on-screen display for clean pictures and video
- Flips itself when the phone is held upside down
- °C or °F, emissivity and correction settings, and a demo mode that needs no camera

## Install

Download the APK from [Releases](https://github.com/CountParadox/OneThermalCam/releases) and open it on your phone.
Android will ask you to allow installs from that source. Needs Android 10 or later and USB host support.

## Windows

`windows/` holds a Windows version with the same palettes, spots, range lock, detail mode, photos and videos. It is one
small program with nothing to install: download `ThermalView.exe` from
[Releases](https://github.com/CountParadox/OneThermalCam/releases). It is not signed, so Windows may warn you the first time. The camera also needs a different USB driver, set once with [Zadig](https://zadig.akeo.ie/):

![The Windows version showing a live picture of a ceiling](docs/windows.png)

*Live from a FLIR One Pro pointed at a ceiling.*

1. Plug the camera in and press its power button.
2. In Zadig, tick **Options > List All Devices** and untick **Options > Ignore Hubs or Composite Parents**.
3. Choose **FLIR ONE Camera** or **FLIR ONE Camera (Composite Parent)**. The USB ID must read `09CB` `1996`. Do not change
   any other device: it would stop working.
4. Choose **libusbK** as the new driver and click **Replace Driver**. WinUSB does not work, because it never passes on the
   request that starts the camera.
5. Unplug the camera, plug it back in, press its power button and open `ThermalView.exe`.

A camera that is switched off still shows up in Windows but sends no picture.

### Use it as a webcam

Press **Use as webcam**, then choose **OBS Virtual Camera** in the other program. It shows the same picture as the window,
including your palette and spots; turn the OSD off for a plain picture. This feeds the virtual camera that comes with
[OBS Studio](https://obsproject.com/), so OBS must be installed, but it does not need to be open. Keep Thermal View running.
Programs that only accept newer-style Windows cameras, such as the Windows Camera app, may not list it.

To build it, run `windows\build.cmd`. It uses the C# compiler that comes with Windows and writes `windows\out\ThermalView.exe`.

## Compatibility

Confirmed working with a USB-C FLIR One Pro on Android 17 and Windows 11. The camera is found by USB ID `09CB:1996`. The decoder also
has a layout for 80x60 sensors, but that has only been tested with made-up data. Other models are untested.

If there is no picture, open **More > Camera information**, tap **Copy**, and include it in an issue. It contains your
camera's serial numbers, so remove those first.

## Temperatures are estimates

The conversion uses published calibration constants from a different FLIR One, not values read from your camera.
Compare against something known and adjust under **More > Emissivity and correction**. Do not rely on the readings for
anything safety-critical, medical or electrical.

## Build

Needs JDK 17 and the Android SDK (platform 35, build tools 35.0.0). Set `ANDROID_HOME`, then:

```
./gradlew assembleRelease
```

The APK is written to `app/build/outputs/apk/release/`. It is signed with your own Android debug key, so it will not
install over a copy signed with a different key.

The `checks` folder holds small programs that test the decoder, picture, alignment and flip logic on a PC:

```
cd app/src/main/java/com/thermalview/app
javac -d ../../../../../../../out FrameParser.java ThermalMath.java Palettes.java Renderer.java Aligner.java Flip.java ../../../../../../../checks/com/thermalview/app/*.java
cd ../../../../../../..
java -cp out com.thermalview.app.Check out/palettes.png
java -cp out com.thermalview.app.AlignCheck
java -cp out com.thermalview.app.FlipCheck
```

## Credits

The USB protocol and calibration constants were worked out by tomas123 and others in the
[EEVblog FLIR One thread](https://www.eevblog.com/forum/thermal-imaging/question-about-flir-one-for-android/) and
documented by [flirone-v4l2](https://github.com/fnoop/flirone-v4l2) (GPL-2.0). The code here is a separate implementation.

Written with [Claude Code](https://claude.com/claude-code). Not affiliated with or endorsed by FLIR or Teledyne.
FLIR and FLIR ONE are trademarks of their owners.

## Licence

[MIT](LICENSE)
