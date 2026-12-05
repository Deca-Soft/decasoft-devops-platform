import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import { BlockedError, HttpError, createClient, handlers } from './commands.mjs';
import { UsageError, parseCommandLine, resolveTarget, tokenFromAzOutput, usageText } from './lib.mjs';

const AZURE_DEVOPS_RESOURCE = '499b84ac-1321-427f-aa17-267ca6975798';
const EXIT_FAILURE = 1;
const EXIT_USAGE = 2;
const EXIT_BLOCKED = 3;

function getToken() {
  const azArgs = ['account', 'get-access-token', '--resource', AZURE_DEVOPS_RESOURCE, '--query', 'accessToken', '-o', 'tsv'];
  // az is a .cmd on Windows, which Node will not spawn without a shell; the arguments are constants.
  const [file, args] = process.platform === 'win32'
    ? [process.env.ComSpec ?? 'cmd.exe', ['/d', '/c', 'az', ...azArgs]]
    : ['az', azArgs];
  return new Promise((resolve, reject) => {
    execFile(file, args, { windowsHide: true, maxBuffer: 1024 * 1024 }, (error, stdout, stderr) => {
      if (error) {
        const firstLine = String(stderr).split(/\r?\n/).find((l) => l.trim() !== '') ?? 'no output';
        reject(new Error(`az account get-access-token failed: ${firstLine.slice(0, 300)}`));
        return;
      }
      try {
        resolve(tokenFromAzOutput(stdout));
      } catch (invalid) {
        reject(invalid);
      }
    });
  });
}

function writeError(error) {
  process.stderr.write(`${JSON.stringify({ error })}\n`);
}

async function main(argv) {
  if (argv.length === 0 || argv[0] === '--help' || argv[0] === 'help') {
    process.stdout.write(`${usageText()}\n`);
    return 0;
  }
  try {
    const parsed = parseCommandLine(argv);
    const config = JSON.parse(await readFile(new URL('./config.json', import.meta.url), 'utf8'));
    const target = resolveTarget(config, parsed.values);
    const request = createClient(await getToken());
    const result = await handlers[parsed.name](request, target, parsed);
    process.stdout.write(`${JSON.stringify(result)}\n`);
    return 0;
  } catch (error) {
    if (error instanceof UsageError) {
      writeError({ message: error.message });
      return EXIT_USAGE;
    }
    if (error instanceof HttpError) {
      writeError({ status: error.status, message: error.message });
      return EXIT_FAILURE;
    }
    if (error instanceof BlockedError) {
      writeError({ message: error.message, ...error.details });
      return EXIT_BLOCKED;
    }
    writeError({ message: error.message, cause: error.cause?.code });
    return EXIT_FAILURE;
  }
}

process.exitCode = await main(process.argv.slice(2));
