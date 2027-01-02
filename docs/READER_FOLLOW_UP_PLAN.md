# Reader follow-up plan

The [January 2, 2027 release](https://github.com/semblable/Lingua_read2/actions/runs/53283867250)
shipped Literata, the Aa font picker and passage preservation in text lessons.
The [staging run](https://github.com/semblable/Lingua_read2/actions/runs/53282400129)
passed 422 Chromium checks across the app. The follow-up adds a separate
Firefox and WebKit reader suite. Real Safari coverage remains open.

## 1. Automate cross-browser checks first

The [reader tests](../client/lingua-read-client/browser-tests/reader-redesign.spec.ts)
use `@reader-cross-browser` for six scenarios. They cover Classic and Modern
passage preservation, font selection and reset, keyboard focus, audio
transcripts and sentence mode.

| Target | Schedule | What it covers |
| --- | --- | --- |
| Chromium | Keep the current two CI jobs on pull requests and staging | Full suite, including narrow windows and touch emulation |
| Playwright Firefox | Pull requests and staging at 1280 px | Desktop layout, font loading, focus and selection |
| Playwright WebKit | Pull requests and staging at 1280 px and with a 390 px touch profile | WebKit rendering and emulated mobile interactions |
| Safari on macOS | Scheduled or before reader releases | Actual Safari fonts, scrolling and native controls |
| Safari on iPhone or iPad | Before reader releases when hardware is available | Real touch input, keyboard, viewport changes and offline reopening |

[Playwright provides Firefox and WebKit builds](https://playwright.dev/docs/browsers).
WebKit gives early feedback on Safari compatibility. Only report Safari coverage
when tests actually run in Safari. Apple supports WebDriver on
[macOS](https://developer.apple.com/documentation/safari-developer-tools/macos-enabling-webdriver)
and on [iOS and iPadOS with a connected Mac](https://developer.apple.com/documentation/safari-developer-tools/ios-enabling-webdriver).
Those runs need a separate WebDriver setup and access to the relevant devices.

### Run the checks

From `client/lingua-read-client`, run the suites in sequence. Both start the
same fixture server on port 4175. Append `--list` to the browser command or
`-- --list` to the reader command to inspect the selected tests.

```sh
npx playwright install chromium firefox webkit
npm run test:browser -- --grep @reader-cross-browser
npm run test:reader
```

- [x] Add a separate [Playwright reader configuration](../client/lingua-read-client/playwright.reader.config.ts).
  It runs 18 checks across three profiles. The default configuration still
  discovers 422 Chromium checks.
- [x] Add a [dedicated CI job](../.github/workflows/_ci-build.yml) that installs
  Firefox and WebKit with `npx playwright install --with-deps firefox webkit`.
  The required client check includes this job. Failure screenshots and traces
  are grouped by project. The tests check loaded font families, visible
  controls, selection and word position across engines.
- [ ] Schedule wider browser coverage after the first six scenarios run reliably.
  Record the browser, operating system and device for each real Safari run.

**Local verification on Windows, January 2, 2027.** All 30 Chromium reader
checks passed. The 18 Firefox and WebKit checks passed on three consecutive
runs. WebKit reported a playback error for the synthetic WAV. The audio
scenario checks transcript layout and word selection only. Real Safari tests
are pending.

## 2. Close reader test gaps

- [x] **Keep the same passage visible.** Classic and Modern now check the same
  word against its original centered position after each font, size, line
  spacing, paragraph spacing and column width change, then after a reset
  with Literata already selected. The width slider is hidden at 520 px and
  below. Narrow WebKit exposed a jump during reset. Word highlights now animate
  only colors so text resizing finishes before scroll restoration.
- [x] **Check offline fonts.** The [isolated Chromium test](../client/lingua-read-client/app-smoke/profiles-reader-fonts.spec.ts)
  downloads a chapter through the book editor and opens it in the reader for
  the first time offline. With the HTTP cache cleared, it checks the actual
  glyphs rendered by precached Literata, previously used EB Garamond and a
  system fallback for uncached Source Serif 4. Restoring connectivity loads
  the selected font in place and keeps the same passage visible. A second
  check reconnects from Downloads and verifies Roboto Slab on return.
- [ ] **Check multilingual lessons.** Cover Arabic, Chinese, Japanese, Korean and
  accented Latin text. Check direction, glyph fallback, clipping, wrapping and
  word selection at normal and large sizes.
- [ ] **Check physical phones.** On iPhone and Android, open Aa with one hand,
  rotate the screen, select a word, open the keyboard and return to the passage.
  Record any obscured controls or unexpected jumps.

## 3. Prioritize reader improvements

| Priority | Proposal | What success looks like |
| --- | --- | --- |
| High | Per-device size, spacing and column width | Changing a phone layout preserves the desktop layout. Existing saves remain usable. |
| High | Warm paper theme | Text, highlights, links and selection remain distinguishable in the reader and preview. |
| High | Compact, Comfortable and Spacious presets | Readers can preview and undo a preset without losing their custom settings. |
| Medium | Letter and word spacing | Both controls work together without breaking selection or clipping text. |
| Medium | Reading ruler | An optional line guide follows the passage without covering vocabulary controls. |
| Low | Paginated reading | Scrolling stays the default. Switching modes retains progress and audio position. |
| Low | Scheduled themes | Readers can choose a schedule and override it manually. |

Keep the [current reading defaults](../SETTINGS.md) while gathering feedback.
Preserve the 90-day access policy, offline reopening after automatic pauses
and the separate manual lock behavior.

## 4. Operational checks

- [ ] Measure bytes transferred on a fresh lesson load, after switching fonts
  and on a repeat visit. Compare the app and static demo before trimming assets.
- [ ] Compare shared DeepL refunds with provider usage in aggregate. The app
  refunds failed requests, including timeouts. The provider may still count a
  request it processed before the timeout.
- [ ] Verify the next scheduled backup completes. In an isolated test, simulate
  partial alert delivery and confirm that the next retry sends only the missed
  notification and clears the pending marker after success.
