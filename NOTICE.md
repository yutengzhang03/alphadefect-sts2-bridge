# Sources and licensing notices

This repository contains an independently implemented visible-game integration for the publicly released AlphaDefect policy. It does not contain the AlphaDefect authors' unreleased livestream bridge or driver.

## AlphaDefect-Public

Source: https://github.com/hmty-CHEN/AlphaDefect-Public

Pinned commit: `51b6ccba61d181740a040be0d76874a8f72ad544`.

The shared observation encoder is fetched into a separate, ignored checkout and referenced at build time. Candidate semantics and portions of the integration follow that source. The upstream MIT license is retained in `licenses/AlphaDefect-MIT.txt`, and its original scope and exclusions are retained in `licenses/AlphaDefect-NOTICE.md`.

## STS2MCP

Source: https://github.com/Gennadiyev/STS2MCP

Used as a reference for real-client UI action routing. The corresponding MIT notice is retained in `mod/AlphaDefectBridge/Actions/THIRD_PARTY_NOTICE.txt`.

## Game material

Slay the Spire 2 is a game by Mega Crit. Running or building this integration requires the user's own compatible installation. Game binaries, assets, decompiled game source, saves, and extracted localization are not distributed in this repository. Third-party licenses do not grant rights to those game files.

The third-party license notices above apply to their respective material; they are not a blanket license grant for all independently authored files in this repository.
