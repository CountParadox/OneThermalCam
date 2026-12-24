# OneThermalCam (Thermal View)

A small, fast Android app for the FLIR One Pro thermal camera (USB-C). It is written in plain Java with no native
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

## Compatibility

Confirmed working with a USB-C FLIR One Pro on Android 17. The camera is found by USB ID `09CB:1996`. The decoder also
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
