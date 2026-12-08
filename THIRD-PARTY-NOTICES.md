# Third-party notices

The owner's web panel (`web/`) bundles, unmodified, the ES module build of
[kazuhikoarase/qrcode-generator](https://github.com/kazuhikoarase/qrcode-generator) 2.0.4
(`dist/qrcode.mjs` from the npm package, as `web/vendor/qrcode.js`; QR code for adding TOTP at the first sign-in),
Copyright (c) 2009 Kazuhiko Arase, MIT license.
Full notice: [licenses/qrcode-generator-MIT.txt](licenses/qrcode-generator-MIT.txt).

The panel's sign-in, page shell and styles (`web/supabase.js`, `web/shell.js`, `web/ui.js`, `web/format.js`,
`web/qr.js`, `web/app.css`) come from the author's own project
[Glebosaurus](https://github.com/wojciech-urbanowski/Glebosaurus) (AGPL-3.0-or-later).

NuGet packages used by the agent (MailKit, MimeKit, Microsoft.Data.Sqlite, Npgsql) are referenced as packages and keep
their own licenses (MIT, PostgreSQL License).
