import ts from 'typescript';
import { readFileSync, writeFileSync } from 'node:fs';

// Standalone pages expose global functions to their hosts. CHM still runs in IE11.
for (const name of ['chm', 'chm-theme', 'help', 'help-theme', 'host', 'preview', 'diff']) {
  const file = 'pages/' + name + '.ts';
  const output = '../Textra.Engine/Resources/';
  const result = ts.transpileModule(readFileSync(file, 'utf8'), {
    fileName: file,
    compilerOptions: { target: name.startsWith('chm') ? ts.ScriptTarget.ES5 : ts.ScriptTarget.ES2020, module: ts.ModuleKind.None },
  });
  writeFileSync(output + name + '.js', '// Generated from editor-web/' + file + '\n' + result.outputText);
}
