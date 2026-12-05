### Logging

- Source-generated logging with `[LoggerMessage]` (CA1848), PascalCase placeholders, `ILogger<T>` with
  the class as category (`docs/20-conventions-from-learn.md` §5). Never interpolate a value into the
  message template.
- Log the operation, the IDs and the outcome. Never a secret, token, connection string, certificate,
  app setting value, prompt or response body, or personal data; this also holds for exception messages
  and anything that reaches the audit log or a transcript.
- Text that came from Azure (tags, names, error messages) is untrusted: log it as a structured value,
  never as part of the template.
