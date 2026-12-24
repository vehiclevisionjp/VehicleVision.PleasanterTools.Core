# VehicleVision.PleasanterTools.Core

VehicleVision.PleasanterTools の各アプリ
（AtomFeed / CalendarFeed / IdentityProvider / Questionnaire ほか）が共通で使う、
コア部分の実装です。**アプリごとにコピーが育ってばらつくのを止める**ために切り出しています。

## PleasanterTools ファミリー

PleasanterTools は、ノーコード／ローコード業務基盤 [Pleasanter](https://pleasanter.org/) の
**「孫の手」として当社が作っているツール群**です。
運営: 株式会社ピー・エム・シー ITソリューション事業部 / PMC Co., Ltd. IT Solution Div.
Core は共通部品で、[Core.Data][nuget-data]・[Core.Mail][nuget-mail]・[Core.Web][nuget-web]・
[Core.Contracts][nuget-contracts]・[Core.Cli][nuget-cli]・[Core.Security][nuget-security]・
[Core.Ldap][nuget-ldap]・[Core.Passkey][nuget-passkey] と、試験用の
[Core.Web.Testing][nuget-testing]・[Core.Cli.Testing][nuget-cli-testing] を nuget.org で公開しています
（安定版 0.9.0。1.0.0 未満のため互換は保証しません）。

### ファミリーの一覧

リポジトリ名は `vehiclevisionjp/VehicleVision.PleasanterTools.<名前>`。社内用 Template は非公開です。
状態は公開済みの最新版（GitHub のリリース。DotNetClient は nuget.org の版）、Core の利用は各リポジトリの `develop` の `.csproj` が
直接参照する `Core.*` パッケージです（試験用の 2 つは除く）。2026-12-24 確認。版はその後も進みます。

| リポジトリ | 何をするものか | 種別 | ライセンス | 状態 | Core の利用 |
|---|---|---|---|---|---|
| [Questionnaire][repo-questionnaire] | Pleasanter に回答を蓄積する Web アンケート・フォーム | アプリ | [デュアル][license-questionnaire] | v0.23.1 | Core.Data・Core.Mail・Core.Security・Core.Web |
| [CalendarFeed][repo-calendarfeed] | Pleasanter のレコードを iCalendar の購読フィードとして公開 | アプリ | [デュアル][license-calendarfeed] | v2.0.1 | Core.Data・Core.Mail・Core.Security・Core.Web |
| [AtomFeed][repo-atomfeed] | Pleasanter のレコードを Atom / RSS フィードとして公開 | アプリ | [デュアル][license-atomfeed] | v0.2.1 | Core.Data・Core.Mail・Core.Security・Core.Web |
| [IdentityProvider][repo-identityprovider] | Pleasanter のユーザー情報で SAML / OpenID Connect の認証を提供 | アプリ | [デュアル][license-identityprovider] | v0.1.4 | Core.Data・Core.Security |
| [McpOAuthWrapper][repo-mcpoauthwrapper] | Pleasanter の MCP サーバーへの OAuth 接続を提供 | アプリ | [デュアル][license-mcpoauthwrapper] | v0.7.0 | Core.Ldap・Core.Passkey・Core.Security |
| [GoogleCalendarSync][repo-googlecalendarsync] | Pleasanter のレコードと Google カレンダーの予定を同期 | アプリ | [デュアル][license-googlecalendarsync] | v0.1.1 | Core.Data・Core.Mail・Core.Security・Core.Web |
| [SiteTreeViewer][repo-sitetreeviewer] | Pleasanter のサイトツリーに権限などの設定を重ねて表示 | アプリ | [デュアル][license-sitetreeviewer] | v0.1.0 | Core.Data・Core.Web |
| [IndexCreator][repo-indexcreator] | Pleasanter のサイト構成に合わせた DB インデックスを管理 | ツール | [デュアル][license-indexcreator] | v0.6.0 | なし |
| [CalendarStyleCreator][repo-calendarstylecreator] | Pleasanter のカレンダーに休日を表示する CSS を生成・配置 | ツール | [デュアル][license-calendarstylecreator] | v0.2.0 | なし |
| [BinaryMigrator][repo-binarymigrator] | 添付ファイルの保管先を Rds・Local・AzureBlob 間で移行 | ツール | [デュアル][license-binarymigrator] | v0.2.0 | なし |
| [DatabaseConverter][repo-databaseconverter] | Pleasanter の DB を SQL Server・PostgreSQL・MySQL 間で変換 | ツール | [デュアル][license-databaseconverter] | v0.2.0 | なし |
| [ExtensionsMigrator][repo-extensionsmigrator] | Pleasanter の拡張機能のファイル管理から Extensions テーブルへの移行を支援 | ツール | [デュアル][license-extensionsmigrator] | v0.1.0-preview.1 | なし |
| [DotNetClient][repo-dotnetclient] | Pleasanter の標準 Web API を呼ぶ .NET クライアント | ライブラリ | [トリプル][license-dotnetclient] | v0.7.1 | Core.Contracts |
| [SessionLink][repo-sessionlink] | Pleasanter のログインを別の .NET アプリから確認 | ライブラリ | [トリプル][license-sessionlink] | v0.8.0 | なし |
| [FeedIngest][repo-feedingest] | RSS / Atom をインポートし、Pleasanter のレコードを作成・更新 | ツール | [デュアル][license-feedingest] | v0.1.0 | Core.Cli・Core.Contracts・Core.Data |
| [MailIngest][repo-mailingest] | POP3 / IMAP のメールをインポートし、Pleasanter のレコードを作成・更新 | ツール | [デュアル][license-mailingest] | v0.1.0 | Core.Cli・Core.Contracts・Core.Data |
| [Core][repo-core] | 各ツールの DB・メール・Web・CLI・認証・契約テストの共通部品 | ライブラリ | [デュアル][license-core] | v0.9.0 | 提供元 |
| Template（社内テンプレート） | 新しいツールのひな形と共通の開発運用を提供 | ツール | AGPL | 開発中（社内用） | なし |

### 名前の付け方

Pleasanter のデータを外へ**出す**側は `…Feed`（AtomFeed・CalendarFeed）、
外のデータを Pleasanter へ**入れる**側は `…Ingest`（FeedIngest・MailIngest）と名付けています。

### ライセンスの使い分け

表の「デュアル」は **AGPL-3.0-or-later と商用の選択制**です。
「トリプル」は **LGPL-3.0-or-later・AGPL-3.0-or-later・商用の選択制**で、アプリへ組み込んで使うライブラリ
（DotNetClient・SessionLink）が使います。LGPL を選べる利用者には条件があります。
公開リポジトリは種類を問わず **CLA（貢献者許諾契約）の対象**とし、未整備のものへは順次導入します。
選択の条件と商用ライセンスの相談先は、表から辿れる各リポジトリの `LICENSING.md` を参照してください。

### 共通の仕組み

| 仕組み | 紹介・詳細 |
|---|---|
| テンプレート | 社内 Template から新しいツールを作り、名前と資料・設定を実態に合わせます。[作成の流れ][family-operations] |
| CI・ブランチ・リリース | CI を通して `develop` → `master`、タグ `vX.Y.Z` で公開します。[ブランチ運用][branch-policy]・[リリース手順][release-guide] |
| 依存の更新 | npm・NuGet は人が必要なときにまとめて更新します。GitHub Actions は Dependabot、脆弱性は監査と dependency-review が検知します。[運用の情報][family-operations] |
| 設定の監査 | 共通の GitHub 設定やファイル・Core 参照版の差を読み取り専用で調べ、自動修復はしません。[監査の範囲][family-operations] |
| 管理画面 | アプリ間で揃える認証・権限・設定などを定めています（各アプリへ反映中）。[共通仕様書][admin-spec] |
| 契約テスト | Core.Web.Testing で管理画面の HTTP 契約を共有し、Questionnaire・SiteTreeViewer の試験が参照しています。[契約テストの方針][contract-policy] |

### 技術マニュアル

導入・設定・使い方は、公開サイト [Pleasanter Technical Manual][technical-manual] の
[ツール別マニュアル][tool-manuals]を参照してください。
この README はファミリーの入口、Core の開発・設計・運用の詳細は以下の各節と `_documents/` に置いています。

## パッケージ

| パッケージ | 内容 |
|---|---|
| `VehicleVision.PleasanterTools.Core.Mail` | メール送信（SMTP / Amazon SES / Azure Communication Services）・設定の読み取り・送信ワーカー（`MailOutboxWorker`） |
| `VehicleVision.PleasanterTools.Core.Data` | DB 接続・方言差・暗号化検査・マイグレーションと排他・適用／状態確認のコマンド |
| `VehicleVision.PleasanterTools.Core.Web` | SAML の設定の読み取りと検証（Pleasanter の cookie による本人確認と SSO の設定は、[SessionLink][sessionlink] へ集約したため削除済み。Issue #290）、パスワード・TOTP・復旧コード・招待・権限表、`*_FILE` の秘密ファイルの読み取り（`SecretFiles`。0.5.0 で公開済み）、共有レート制限（`SharedRateLimiter`。0.5.0 で公開済み）と、同時実行・日（タイムゾーン）・メモリ内の数え・429／503／JSON-RPC の応答・メトリクスを足した共通のレートリミッター（0.7.0 で公開済み。[方針](_documents/Core.Web-共通化の方針.md#共通のレートリミッターissue-271親-137)） |
| `VehicleVision.PleasanterTools.Core.Contracts` | 製品群で共通の値（終了コードの値・`VVPT_PLEASANTER_*` の環境変数名）。定数だけで、処理を持たない |
| `VehicleVision.PleasanterTools.Core.Security` | 秘密の暗号化（`SecretProtector`。AES-256-GCM・`v2$` 書式）と、鍵ファイルへの安全な書き出し（`SecretKeyFile`・`SecretKeyCommand`。0.5.0 から）、許可・拒否の評価器（`AccessEvaluator`。拒否が許可に勝つ。0.7.0 から）、Windows 認証のログイン名規則（`WindowsLoginResolver`。0.7.0 から）。TOTP の照合（`TotpCode`）と、使用済みの時間枠・試行制限・1 回だけ使える票の契約とメモリの実装（`AttemptGuard` など。0.9.0 から）。BCL だけに依存し、ASP.NET Core を持たない CLI からも参照できる。0.4.0 から公開 |
| `VehicleVision.PleasanterTools.Core.Ldap` | LDAP の ID・パスワードの検証（検索用アカウントで DN を引いて再バインド）。LDAPS／StartTLS が必須で、証明書の検証は無効にできない。0.9.0 から公開 |
| `VehicleVision.PleasanterTools.Core.Passkey` | Pleasanter 本体に登録済みのパスキーの検証（UV 必須・チャレンジは使い捨て）。本体の DB へは書かない。外部依存は `Fido2` だけ。0.9.0 から公開 |
| `VehicleVision.PleasanterTools.Core.Cli` | CLI の共通部品（共通のオプション・出力・終了コードの合成・環境変数と API キーの読み取り・シェル補完）。[CLI の共通仕様書][cli-spec] |
| `VehicleVision.PleasanterTools.Core.Web.Testing` | 試験用。管理画面の HTTP 契約の xUnit 基底クラス。C1〜C5 と、安全性の契約（C7・C10・C12・C13・C14・C19・C20・C21）は 0.1.0 から、パスキーの契約は 0.3.0 から含まれる |
| `VehicleVision.PleasanterTools.Core.Cli.Testing` | 試験用。CLI の契約テストの xUnit 基底クラス（ヘルプ・エラーの ASCII、結果の出力先、終了コード表など）。各ツールが自分のテストで回す |

対応 RDBMS は SQL Server / PostgreSQL / MySQL（本番）と SQLite（簡易セットアップ・デバッグ用）です。

試験用パッケージはアプリ本体ではなく試験プロジェクトから参照します。
ホストの実装方法と現在の検証結果は
[契約テストの方針][contract-policy]を参照してください。

## アプリ固有の値は引数で渡す

環境変数の接頭辞・SQLite のファイル名・ロック名・マイグレーションの置き場は、アプリごとに違います。
Core には書かず、呼び出し側が渡します。

```csharp
var options = MailOptions.FromConfiguration(configuration, "QUESTIONNAIRE_MAIL_");

var connectionString = DatabaseConnectionString.Resolve(
    provider, configured, contentRootPath,
    sqliteFileName: "questionnaire.db",
    settingName: "QUESTIONNAIRE_DB_CONNECTIONSTRING");

var migrator = new DatabaseMigrator(
    typeof(M0001_InitialSchema).Assembly,
    lockName: "questionnaire-startup-migrations");
```

Pleasanter の cookie による本人確認（Pleasanter SSO）は Core.Web には置きません。
NuGet の `VehicleVision.PleasanterTools.SessionLink` を使ってください（置き換えの対応表は SessionLink の利用マニュアル）。

何を Core.Web へ移し、何をアプリに残したかは [`_documents/Core.Web-共通化の方針.md`][web-policy]。

### SAML 設定とマイグレーションコマンド（0.1.0 に含まれる）

```csharp
var saml = SamlOptions.FromConfiguration(
    configuration, prefix: "APP_",
    registerRoles: ["Editor", "Administrator"], defaultRegisterRole: "Editor");

// DB と外部設定を合成する場合は FromValues(valueOf, 設定キー型, …) を使う。
var keys = new SamlSettingKeys("APP_");
// 設定の誤りは AuthenticationSettingException（InvalidOperationException の派生）。
// Error と Arguments から、アプリの多言語例外へ変換できる。

if (MigrationCommand.IsRequested(args))
{
    return await MigrationCommand.RunAsync(migrator, provider, connectionString, args);
}
```

役割はアプリが名前の一覧と既定を渡します。アプリの列挙の数値・複合表記の解釈や
ITfoxtec への設定変換はアプリに残します。既存アプリのアダプターの手順は上記の方針を参照してください。

コマンドは `--migrate`（適用）と `--migrate-status`（未適用ありなら終了コード 1）を受け付けます。
DB の待機は `--wait-for-db=N`、ロックの待機は `RunAsync` の `lockTimeout`
（省略時は `AppDatabase.DefaultMigrationLockTimeout`）で指定します。
**AtomFeed・CalendarFeed は、置き換え後に適用前の一覧と適用件数が出るようになります。**
状態の確認はスキーマを適用しませんが、新規 SQLite DB に空の `VersionInfo` 表を作る場合があります。

**Core 側の実装は 0.1.0 で公開済みです。各アプリの置き換えは、Core とは別の作業です。**

### 認証の基盤（Issue #92・#99。0.1.0 に含まれる）

**読むのは既存の保存値すべて、書くのは新しい 1 方式**です。互換方式の enum は廃止しました。
preview.14 までの API からは破壊的変更で、0.1.0 はその後の形です（preview.14 の API を使うアプリはありませんでした）。

| 部品 | 読むもの | 新しく書くもの |
|---|---|---|
| `new PasswordHasher()` | `v1$反復$塩$ハッシュ` の 32・64 バイト | 同じ書式の PBKDF2-HMAC-SHA512、210000 回・塩 16 バイト・ハッシュ 64 バイト |
| `new TotpService()` | 空白と ASCII ハイフンを除いた 6 桁の ASCII 数字、前後 1 枠 | 20 バイトの Base32 共有鍵、要素別にエスケープした登録 URI |
| `new SecretProtector(base64Key)`（`Core.Security`） | 文脈つき `v1:`・`v2$`、文脈なしの旧 `v1$` | `Protect(plaintext, context)` による文脈必須の `v2$` のみ |

パスワードは空・null を生成時に拒否し、検証時は不一致にします。保存値の反復は符号・空白なしの正数、
塩は非空です。照合成功時に、回数が現行未満かハッシュが 32 バイトなら `NeedsRehash` を返します。
不正な保存値の検証は不一致、`NeedsRehash(stored)` は true です。
TOTP の不正な入力・共有鍵は不一致です。同じ時間枠の再使用防止はアプリが担います。
暗号の復号失敗は旧 `v1:` も含めて null に統一し、呼び出し側で必ず失敗を判定します。
文脈なしの暗号 API は廃止しましたが、旧 `v1$` は `Unprotect(value, context)` で引き続き読めます。

`RecoveryCode` は新規 64 バイト・既存 32 バイトも検証できる塩つき PBKDF2、
`InvitationToken` は小文字 16 進の SHA-256、
`AdminPermissions<TRole>` はアプリから渡された表だけを扱います。
鍵の自動生成・アプリの役割・環境変数名・認証の入口は持ちません。
旧 SHA-256 復旧コードは再発行、旧 Base64 招待は再招待で移行し、旧形式へのフォールバックは残しません。

**この変更は 0.1.0 で公開済みです。各アプリの置き換えは別作業です。**
旧書式の詳細と各アプリの追随手順は
[Core.Web 共通化の方針](_documents/Core.Web-共通化の方針.md#認証の基盤の共通化issue-92)を参照してください。

### 共通のレートリミッター（Issue #271。0.7.0 で公開）

`Core.Web` に、複数台で数えを共有する固定窓（`SharedRateLimiter`）に加えて、**同時実行の制限・日の窓（タイムゾーン指定）・メモリ内の数え・
429／503／JSON-RPC の応答・メトリクス・保管先の失敗時の方針（`LocalFallback`〔既定〕／`FailOpen`／`FailClosed`）**を追加します。既存の API と既定の挙動は変えません。
Redis の実装は Core に置かず、アプリが契約（`IRateLimitCounterAdvanced`）を実装します。
設計・窓の方式の判断・採用側の移行は [Core.Web 共通化の方針][web-policy]。**鍵には秘密を入れないでください**（鍵は保管先とログに残ります）。

```csharp
// 利用者ごと・全体・同時実行・日。保管先の障害では通す
services.AddInMemoryRateLimitCounter(); // 複数台なら、アプリが IRateLimitCounter（Redis・DB）を登録する
services.AddSharedRateLimiter(o => o.FailureMode = RateLimitFailureMode.FailOpen);
services.AddRateLimitGuard("mcp", o =>
{
    o.MaxConcurrentPerSubject = 4;
    o.AddRule("window", RateLimitScope.Subject, 120, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
    o.AddRule("day", RateLimitScope.Subject, 5000, RateWindow.Daily("Asia/Tokyo"));
});
app.MapPost("/mcp", Proxy).RequireRateLimitGuard("mcp", http => http.User.FindFirst("user_id")?.Value);
```

## 配布と参照（nuget.org）

nuget.org へ配布します（`VehicleVision.PleasanterTools.Core.` で始まるパッケージ。一覧は上の「パッケージ」）。
**認証なしで取得できる**ので、参照するリポジトリは、`PackageReference` を書くだけです
（`nuget.config` の追加も、トークンも要りません）。

```xml
<PackageReference Include="VehicleVision.PleasanterTools.Core.Mail" Version="0.9.0" />
```

- 公開は、タグ `vX.Y.Z` の push で `release.yml` が行います（Trusted Publishing。API キーは持ちません）。
  手順は [`_documents/リリース手順書.md`][release-guide]
- **nuget.org に出した版は削除できません**（非推奨にできるだけ）。壊したまま出すより、出さない方が安い
- **次の版（未公開）には、破壊的変更があります。** `Core.Web` の非推奨の委譲型 `SecretProtector` を削除しました（Issue #234）。
  `Core.Web.SecretProtector` を使っているコードは、`using VehicleVision.PleasanterTools.Core.Security;` の
  `SecretProtector` へ置き換えてください。API・暗号文の書式・鍵は同じで、データの移行は要りません。
- **安定版 0.9.0 を 2026-12-23 に公開しました**（タグ `v0.9.0`。パッケージ 10 本はすべて同じ版）。
  `Core.Ldap` と `Core.Passkey` を新しく公開し、`Core.Security` に TOTP の照合と試行制限の部品を追加しました。
  公開 API の追加です（破壊的変更はありません）。実物の Active Directory・Pleasanter 本体・認証器では未確認です。
- 安定版 0.8.0 を 2026-12-18 に公開しました（タグ `v0.8.0`。パッケージ 8 本はすべて同じ版）。
  `Core.Web` の Pleasanter SSO 用の公開 API を削除しました。本人確認と所属確認には
  [SessionLink 0.7.0](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SessionLink/releases/tag/v0.7.0)
  を使用してください。[置き換え先の一覧](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/pull/305)
  には `AuthenticationSettingError` の数値が変わる範囲も記載しています。
  メール設定とパスキー再認証の `ToString()` は秘密値を出力しません。
- 安定版 0.7.0 を 2026-12-17 に公開しました（タグ `v0.7.0`。パッケージ 8 本はすべて同じ版）。
  公開 API の追加です（破壊的変更はありません）。
  `Core.Security` に、許可・拒否の評価器（`AccessEvaluator`）と Windows 認証のログイン名規則（`WindowsLoginResolver`）を追加しました。
  ほかに共通のレートリミッター（`Core.Web`）と、メールのローカル部指定（`Core.Mail`）です。
- 安定版 0.6.1 を 2026-12-16 に公開しました（タグ `v0.6.1`。パッケージ 8 本はすべて同じ版）。
  `Core.Data` の `Microsoft.Bcl.Cryptography` を、脆弱性（GHSA-jhxf-6qff-p2jg）の修正版 10.0.16 へ固定しました。公開 API の変更はありません。
- 安定版 0.6.0 を 2026-12-01 に公開しました（タグ `v0.6.0`。パッケージ 8 本はすべて同じ版）。
  `Core.Web` の委譲型 `SecretProtector` に `[Obsolete]` を付けました（削除は 1.0.0 までに行います。挙動の変更はありません）。
- 安定版 0.5.0 は 2026-11-30 に公開しました（タグ `v0.5.0`。パッケージ 8 本はすべて同じ版）。
  公開 API の追加です（破壊的変更はありません）。
  `Core.Web` に、`*_FILE` の秘密ファイルの読み取り（`SecretFiles`）と共有レート制限（`SharedRateLimiter` ほか）を追加しました。
  `Core.Mail` にはメール送信ワーカー（`MailOutboxWorker` ほか）、
  `Core.Security` には鍵ファイルの安全な書き出し（`SecretKeyFile`）を追加しました。
  パスキーは、資格情報 ID・公開鍵の上限の検査と `Fido2Configuration` の明示を足しました。
  巨大な応答は、500 ではなく 400・401 を返します。
- 安定版 0.4.1 を 2026-11-29 に公開しました（タグ `v0.4.1`。パッケージ 8 本はすべて同じ版）。
  `Core.Cli` の補完で、提供元が時間切れの後に始まると呼ばれない不具合を直しました。公開 API の変更はありません。
- 安定版 0.4.0 を 2026-11-29 に公開しました（タグ `v0.4.0`。パッケージ 8 本はすべて同じ版）。
  新パッケージ `Core.Security`（秘密の暗号化 `SecretProtector`。ASP.NET Core に依存しない）を追加しました。
  `Core.Web` の `SecretProtector` は、これへ委譲する互換の型として残しています（既存の利用側は壊れません）。
  `Core.Data` 経由で、SQL Server のドライバ（`Microsoft.Data.SqlClient` 8）と 11.x 世代の依存（Npgsql・SQLite など）が届きます。
  SqlClient 8 は接続の既定値（`MultiSubnetFailover`・`Connect Timeout`）が変わるので、複数サブネットの環境では接続文字列を確認してください。
  `Pkcs` の固定は外しました（SqlClient 8 などから修正版が解決されます）。
- 安定版 0.3.0 は 2026-11-25 に公開しました（タグ `v0.3.0`。パッケージ 7 本はすべて同じ版）。
  管理画面のパスキー（WebAuthn）の API・ストア・移行（`M10008`・`M10009`）と、依存の更新を含みます。
  `Core.Data` の移行を回すアプリは、0.3.0 へ上げると、起動時の移行で空の表 2 つ（`Core_AdminPasskeys`・`Core_AdminPasskeyChallenges`）が作られ、
  `Core_AdminSessions` に NULL 可の `Via` 列が足されます（移行の権限を確認してください）。
  その前の安定版 0.2.0 は 2026-11-11 に公開しました（タグ `v0.2.0`。パッケージはすべて同じ版。
  Contracts・Cli・Cli.Testing は 0.2.0 が初めての公開）。
  その前の安定版 0.1.0 は 2026-10-30 に公開しました（タグ `v0.1.0`。当時のパッケージはすべて同じ版）。
  プレビュー版は、Mail・Data が preview.2〜15、Web が preview.10〜15、Web.Testing が preview.11〜15 です
- 0.1.0-preview.1 だけは GitHub Packages に公開しました（認証が要る）
- 各パッケージの版一覧は nuget.org で確認できます。
  [Mail][mail-versions] / [Data][data-versions] / [Web][web-versions] / [Web.Testing][testing-versions] /
  [Contracts][contracts-versions] / [Cli][cli-versions] / [Cli.Testing][cli-testing-versions]

[mail-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.mail/index.json
[data-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.data/index.json
[web-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.web/index.json
[testing-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.web.testing/index.json
[contracts-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.contracts/index.json
[cli-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.cli/index.json
[cli-testing-versions]: https://api.nuget.org/v3-flatcontainer/vehiclevision.pleasantertools.core.cli.testing/index.json

## バージョン

セマンティックバージョニング（`vX.Y.Z`）。1.0.0 未満は互換を保証しません。
パッケージはすべて同じ版で出します。`Directory.Build.props` の `VersionPrefix` が単一情報源です。
タグ `vX.Y.Z` を打つと `release.yml` が公開します。

## 開発

```bash
dotnet build
dotnet test
```

- SDK は `global.json`（10.0.100 / `latestFeature`）。**各アプリの `global.json` と同じ値に保つこと。**
- 依存のバージョンは `Directory.Packages.props` が単一情報源（Central Package Management）。
- ブランチは `develop` から切り、PR の base も `develop` にする。

## ドキュメントと規約

| 文書 | 内容 |
|---|---|
| [コア化の方針][core-policy] | 何を Core に置くか、アプリ固有の値の渡し方、アプリの採用手順、移行の状況 |
| [Core.Web 共通化の方針][web-policy] | Core.Web へ移したもの・移さなかったもの、アプリ固有の値の受け口、各アプリの置き換え手順 |
| [ブランチ運用方針][branch-policy] | ブランチ・PR・CI・ブランチ保護 |
| [リリース手順書][release-guide] | 版の付け方と公開の手順 |
| [CONTRIBUTING.md][contributing] | 貢献のしかたと CLA |
| [.github/copilot-instructions.md][instructions] | 規約の全文（`AGENTS.md` はここから生成） |

## ライセンス

デュアルライセンス（AGPL-3.0-or-later OR 商用）。[LICENSING.md][license-core] を参照してください。

[repo-questionnaire]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Questionnaire
[repo-calendarfeed]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarFeed
[repo-atomfeed]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.AtomFeed
[repo-identityprovider]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IdentityProvider
[repo-mcpoauthwrapper]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.McpOAuthWrapper
[repo-indexcreator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IndexCreator
[repo-calendarstylecreator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarStyleCreator
[repo-binarymigrator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.BinaryMigrator
[repo-databaseconverter]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.DatabaseConverter
[repo-dotnetclient]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.DotNetClient
[repo-feedingest]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.FeedIngest
[repo-mailingest]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.MailIngest
[repo-googlecalendarsync]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.GoogleCalendarSync
[repo-sitetreeviewer]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SiteTreeViewer
[repo-extensionsmigrator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.ExtensionsMigrator
[repo-sessionlink]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SessionLink
[repo-core]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core
[sessionlink]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SessionLink
[license-questionnaire]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Questionnaire/blob/develop/LICENSING.md
[license-calendarfeed]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarFeed/blob/develop/LICENSING.md
[license-atomfeed]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.AtomFeed/blob/develop/LICENSING.md
[license-identityprovider]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IdentityProvider/blob/develop/LICENSING.md
[license-binarymigrator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.BinaryMigrator/blob/develop/LICENSING.md
[license-databaseconverter]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.DatabaseConverter/blob/develop/LICENSING.md
[license-mailingest]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.MailIngest/blob/develop/LICENSING.md
[license-mcpoauthwrapper]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.McpOAuthWrapper/blob/develop/LICENSING.md
[license-googlecalendarsync]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.GoogleCalendarSync/blob/develop/LICENSING.md
[license-sitetreeviewer]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SiteTreeViewer/blob/develop/LICENSING.md
[license-indexcreator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IndexCreator/blob/develop/LICENSING.md
[license-calendarstylecreator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarStyleCreator/blob/develop/LICENSING.md
[license-extensionsmigrator]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.ExtensionsMigrator/blob/develop/LICENSING.md
[license-dotnetclient]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.DotNetClient/blob/develop/LICENSING.md
[license-sessionlink]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.SessionLink/blob/develop/LICENSING.md
[license-feedingest]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.FeedIngest/blob/develop/LICENSING.md
[license-core]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/LICENSING.md
[nuget-data]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Data
[nuget-mail]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Mail
[nuget-web]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Web
[nuget-testing]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Web.Testing
[nuget-contracts]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Contracts
[nuget-security]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Security
[nuget-ldap]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Ldap
[nuget-passkey]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Passkey
[nuget-cli]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Cli
[nuget-cli-testing]: https://www.nuget.org/packages/VehicleVision.PleasanterTools.Core.Cli.Testing
[family-operations]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/ファミリーの共通運用の情報.md
[branch-policy]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/ブランチ運用方針.md
[release-guide]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/リリース手順書.md
[admin-spec]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/管理画面の共通仕様書.md
[contract-policy]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/管理画面の共通仕様/契約テストの方針.md
[cli-spec]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/CLIの共通仕様書.md
[core-policy]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/コア化の方針.md
[web-policy]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/_documents/Core.Web-共通化の方針.md
[contributing]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/CONTRIBUTING.md
[instructions]: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.Core/blob/develop/.github/copilot-instructions.md
[technical-manual]: https://pleasanter.docs.vehiclevision.jp/
[tool-manuals]: https://pleasanter.docs.vehiclevision.jp/tools/
