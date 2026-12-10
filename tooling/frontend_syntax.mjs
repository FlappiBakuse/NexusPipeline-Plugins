import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { frontendExtensions } from './frontend_inputs.mjs';

class SyntaxCheckError extends Error {
  constructor(reason, alternative) {
    super(reason);
    this.alternative = alternative;
  }
}

function inspect(folder, root, ts) {
  let files = 0;
  for (const entry of fs.readdirSync(folder, { withFileTypes: true })) {
    const full = path.join(folder, entry.name);
    if (entry.isSymbolicLink()) {
      throw new SyntaxCheckError('Linked frontend source: ' + full, '将对应源码放入插件源码根的普通文件。');
    }
    if (entry.isDirectory()) files += inspect(full, root, ts);
    else if (/\.(?:ts|js|mjs|cjs)$/.test(entry.name)) {
      const relative = path.relative(root, full).replaceAll('\\', '/');
      const kind = relative.endsWith('.ts') ? ts.ScriptKind.TS : ts.ScriptKind.JS;
      const tree = ts.createSourceFile(relative, fs.readFileSync(full, 'utf8'), ts.ScriptTarget.Latest, false, kind);
      const diagnostic = tree.parseDiagnostics[0];
      if (diagnostic) {
        const { line, character } = tree.getLineAndCharacterOfPosition(diagnostic.start ?? 0);
        const message = ts.flattenDiagnosticMessageText(diagnostic.messageText, '\n');
        throw new SyntaxCheckError(`${relative}:${line + 1}:${character + 1}: TS${diagnostic.code} ${message}`,
          '修复列出的 TypeScript 或 JavaScript 源码位置，再用相同插件选择复验。');
      }
      files++;
    }
  }
  return files;
}

function main() {
  const options = new Map();
  for (let index = 2; index < process.argv.length; index += 2) options.set(process.argv[index], process.argv[index + 1]);
  const root = options.get('--root'), modules = options.get('--modules');
  const selected = process.argv.flatMap((item, index) => item === '--extension' ? [process.argv[index + 1]] : []);
  if (!root || !modules || !path.isAbsolute(root) || !path.isAbsolute(modules)) {
    throw new SyntaxCheckError('Pass absolute --root and --modules paths',
      '传入 Plugins 仓绝对路径和 build_frontend.mjs 工作根内的 node_modules 绝对路径。');
  }
  const allowed = frontendExtensions(root);
  if (new Set(selected).size !== selected.length || selected.some(name => !allowed.includes(name))) {
    throw new SyntaxCheckError('Invalid frontend selection: ' + selected.join(', '),
      '为每个声明了前端的插件只传一次 --extension，或省略该参数检查全部源码。');
  }
  const ts = createRequire(path.join(modules, 'package.json'))('typescript');
  if (ts.version !== '5.9.3') {
    throw new SyntaxCheckError('Frontend syntax check requires TypeScript 5.9.3; found ' + ts.version,
      '用 build_frontend.mjs 的依赖锁装配工作根，再将其 node_modules 传给 --modules。');
  }
  const directories = selected.length
    ? ['plugins/managed/frontend-ui/src', ...selected.map(name => 'plugins/managed/' + name + '/frontend/src')]
    : ['plugins/managed', 'tests/frontend', 'tooling'];
  const files = directories.reduce((total, directory) => total + inspect(path.join(root, directory), root, ts), 0);
  process.stdout.write(JSON.stringify({ status: 'PASS', scope: 'TypeScript and JavaScript syntax', files }, null, 2) + '\n');
}

try {
  main();
} catch (error) {
  const alternative = error instanceof SyntaxCheckError ? error.alternative
    : '检查源目录、插件声明和工作根中的锁定依赖。需要时用 build_frontend.mjs 重新装配依赖。';
  console.error([
    '  原因: ' + error.message,
    '  禁止绕过: 禁止跳过语法检查、手改依赖锁以换用编译器或伪造 PASS 回执。',
    '  替代方案: ' + alternative,
    '  复验命令: node tooling/frontend_syntax.mjs --root "$pluginsRoot" --modules "$modulesRoot"'
  ].join('\n'));
  process.exitCode = 1;
}
