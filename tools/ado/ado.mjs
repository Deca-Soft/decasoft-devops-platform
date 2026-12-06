import { readFile } from 'node:fs/promises';
import { BlockedError, CompletionFailedError, HttpError, UnconfirmedCompletionError, createClient, getAzToken, handlers } from './commands.mjs';
import { UsageError, parseCommandLine, resolveTarget, usageText } from './lib.mjs';

const EXIT_FAILURE = 1;
const EXIT_USAGE = 2;
const EXIT_BLOCKED = 3;
const EXIT_UNCONFIRMED = 4;
const EXIT_COMPLETION_FAILED = 5;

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
    const request = createClient(await getAzToken());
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
    if (error instanceof UnconfirmedCompletionError) {
      writeError({ message: error.message, ...error.details });
      return EXIT_UNCONFIRMED;
    }
    if (error instanceof CompletionFailedError) {
      writeError({ message: error.message, ...error.details });
      return EXIT_COMPLETION_FAILED;
    }
    writeError({ message: error.message, cause: error.cause?.code });
    return EXIT_FAILURE;
  }
}

process.exitCode = await main(process.argv.slice(2));
