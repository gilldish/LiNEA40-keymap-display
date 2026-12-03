# LiNEA40 Keymap Display

自作キーボード **LiNEA40**（ZMK ファームウェア、右手トラックボール、41 キー / 23 レイヤー）のための Windows 用キーマップ表示アプリです。

現在のレイヤー名とキーマップを小さなオーバーレイウィンドウに常時表示し、キーを押すとそのキーが光ります。左右のバッテリー残量も表示します。

## 主な機能

- 現在レイヤーの表示（「00 BASE」形式）とレイヤーごとのキーマップ表示（全 23 レイヤー）
- キー押下のリアルタイム発光（ホールドタップは押下時点の信号で表示を予測切替）
- Shift 押下中はラベルが Shift 側に切替（英字は大文字）
- バッテリー残量表示（左右）
- ダーク / ライトテーマ、透明度調整（全体・背景・キー文字の 3 スライダー連動）
- クリック透過（ヘッダー帯はドラッグ・右クリックメニュー・×ボタンが有効）
- 比率固定リサイズ、四隅・四辺からのリサイズ
- トレイ常駐、Windows ログオン時の自動起動（切替可能）

## 動作環境

- Windows 11（Windows 10 でも動作する想定）
- .NET Framework 4.8（Windows 標準搭載のため、ランタイムのインストールは不要）
- ファームウェア側の拡張（下記）書き込み済みの LiNEA40

## データの流れ

| 情報 | 経路 |
|---|---|
| レイヤー / バッテリー | BLE GATT 独自サービスの STATE 特性、または USB raw HID（第 2 HID インターフェース） |
| ホールドタップの押下信号 | 同サービスの EVENT 特性 / USB raw HID（押下時点で送られる） |
| 通常キーの発光 | Windows Raw Input フックでキーコードを受け取り、定義 JSON で位置に解決 |

## ファームウェア要件

キーボード側ファームウェアに layer-probe 拡張が必要です。

- リポジトリ: [gilldish/zmk-config-LiNEA40](https://github.com/gilldish/zmk-config-LiNEA40)
- ブランチ: `20261203-keymap-display`（[PR #3](https://github.com/gilldish/zmk-config-LiNEA40/pull/3) で `main` へ提案中。マージまではこのブランチを使用）
- 標準ビルドワークフロー「★LiNEA40 keypress reconnect AUTO」で右手のみ書き込めば動作します（左手の再書き込みは不要）

拡張内容: STATE 特性 `[layer, batt_central, batt_peripheral]`、EVENT 特性 `[0x03, position, state]`（ホールドタップ位置のみ）、USB raw HID チャンネル（`CONFIG_USB_HID_DEVICE_COUNT=2`）。

## ビルド方法

.NET SDK（8 以降）でビルドします。ターゲットは .NET Framework 4.8（`net48`）で、参照アセンブリは NuGet パッケージ `Microsoft.NETFramework.ReferenceAssemblies` 経由で取得されるため、Windows / Linux のどちらでもビルドできます（exe が実行できるのは Windows のみ）。

```sh
dotnet build app/LiNEA40KeymapDisplay.csproj -c Release
```

出力: `app/bin/Release/net48/LiNEA40KeymapDisplay.exe`（+ `Newtonsoft.Json.dll`、`LiNEA40KeymapDisplay.exe.config`）

配布時は exe と同じフォルダに `LiNEA40-keymap.json` を置いてください（無くても exe 内蔵の定義で動作します）。

## キーマップ定義 JSON の更新と配布

- 定義ファイルは `definition/LiNEA40-keymap.json` です。`generated_at`（生成日時）と生成元キーマップのコミットハッシュを含みます。
- 生成は `generator/generate_definition.py`（Python 3、標準ライブラリのみ）が担います。zmk-config-LiNEA40 の同一コミットから `config/LiNEA40.keymap`、`LiNEA40.dtsi`、`20261027_layers.h`、`LiNEA40_right.overlay` を入力に、決定的に変換します。

  ```sh
  python3 generator/generate_definition.py \
      --keymap LiNEA40.keymap --dtsi LiNEA40.dtsi \
      --layers-header 20261027_layers.h --right-overlay LiNEA40_right.overlay \
      --repo gilldish/zmk-config-LiNEA40 --commit <hash> \
      --out definition/LiNEA40-keymap.json
  ```

- 配布経路: 生成した JSON をこのリポジトリにコミットし、アプリ側は設定画面の「定義を更新」ボタンを押したときだけ `https://raw.githubusercontent.com/gilldish/LiNEA40-keymap-display/main/definition/LiNEA40-keymap.json` から取得します（自動取得はしません）。更新結果（更新された / 更新なし / エラー）は必ず画面に表示されます。
- exe と同じフォルダに `LiNEA40-keymap.json` を置いた場合はそちらが優先され、どちらも無い場合は exe 内蔵の定義を使います。

## リポジトリ構成

```
app/          アプリ本体（C# / WinForms、.NET Framework 4.8）
definition/   キーマップ定義 JSON
generator/    定義 JSON の生成スクリプト
```
