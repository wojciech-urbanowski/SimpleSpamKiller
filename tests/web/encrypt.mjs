// Test zgodności szyfrowania strony z programem (WebPanelTests.BrowserEncryption_DecryptsWithAgentKey): ładuje
// web/crypto.js (moduł bez importów – przez data: URL, niezależnie od ustawień modułów Node), szyfruje tekst kluczem
// publicznym agenta i wypisuje JSON { fingerprint, enc, key }. Użycie: node encrypt.mjs <web/crypto.js> <SPKI base64> <tekst>
import { readFile } from 'node:fs/promises';

const [cryptoPath, publicKey, text] = process.argv.slice(2);
const source = await readFile(cryptoPath, 'utf8');
const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);
const fingerprint = await module.keyFingerprint(publicKey);
const encrypted = await module.encryptPassword({ publicKey, keyFingerprint: fingerprint }, text);
process.stdout.write(JSON.stringify({ fingerprint, ...encrypted }));
