// IIS không trả tệp đuôi .data (404), nên kho dữ liệu trong trình duyệt được phát hành dưới đuôi .bin.
const fs = require('node:fs');
const path = require('node:path');
const root = path.join(__dirname, '..');
const target = path.join(root, '.angular', 'pglite');
fs.mkdirSync(target, { recursive: true });
fs.copyFileSync(path.join(root, 'node_modules/@electric-sql/pglite/dist/pglite.data'), path.join(target, 'pglite-fs.bin'));
