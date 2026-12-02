# Contributing to Voltrix

Thanks for helping improve Voltrix. Everyone is welcome to contribute, whether you fix a typo, report a bug, or add a feature.

## Ways to contribute

- **Report bugs** and suggest improvements through issues.
- **Fix bugs or add features** through pull requests.
- **Improve documentation**, including the README and `vlt` command reference.
- **Add device keymap profiles** (see "Device profiles" below).
- **Test on other hardware** and distributions, and report what works.

## Reporting a bug

Please include:

1. Your distribution, GPU and driver, and display backend (nested preview or login session).
2. Steps to reproduce the problem.
3. What you expected and what happened instead.
4. Relevant logs. Developer mode helps:

   ```bash
   vlt developer enable
   vlt logs save
   ```

   Check the log before attaching it. Remove private information such as usernames, paths, network names and device names you don't want public.

## Setting up

1. Fork the repository and clone your fork.
2. Install the requirements listed in the README (.NET SDK 8 and 10, a stable Rust toolchain, `make`, and the native development libraries).
3. Build with `./Build.sh`.
4. Test with the nested preview, which doesn't replace your current desktop:

   ```bash
   ./Preview.sh
   ```

   Don't launch the direct DRM/udev session over another active compositor.

## Submitting a pull request

1. Create a branch from `main` with a short descriptive name.
2. Keep each pull request focused on one change.
3. Build and test your change in the nested preview before submitting.
4. Describe what changed, why, and how you tested it.
5. Mention the hardware and distribution you tested on.

## Code guidelines

- Match the style of the code around your change.
- Rust: run `cargo fmt` and `cargo clippy` in `compositor/` when possible, and avoid blocking calls (file I/O, process waits) on the compositor's render or input path.
- C# / Avalonia: keep slow work (file reads, process calls, decoding) off the UI thread.
- Don't commit build output, logs, or personal files.
- Don't add dependencies, assets, or fonts without checking their license.

## Device profiles

To add support for a keyboard or laptop:

1. Add `manager/device-profiles/<stable-device-name>.json`, using the existing Lenovo profile as an example.
2. Get exact input device names from `/proc/bus/input/devices`.
3. Verify what each key emits, including Fn and firmware modes.
4. Document the device and its limitations in the README.

## License of contributions

Voltrix is licensed under the BSD 3-Clause License. By submitting a contribution, you agree that it is licensed under the same BSD 3-Clause License, and that you have the right to submit it.

Only contribute code and assets that you wrote yourself, or that come from a source with a license compatible with BSD 3-Clause. If you include third-party material, note its source and license in your pull request so it can be added to `THIRD_PARTY_NOTICES.md`.

## Credit

Contributors keep credit for their work through the repository's commit history. Anyone may fork Voltrix, as long as they follow the BSD 3-Clause License by keeping the copyright notice and license text.

## Be respectful

Be kind and constructive with everyone. Harassment and personal attacks are not tolerated. Disagree with ideas, not people.
