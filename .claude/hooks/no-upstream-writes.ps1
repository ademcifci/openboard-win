# PreToolUse guard: refuses shell commands that would write to the upstream repo (igorsyrbu/openboard).
# Reads (gh pr view/list/diff, gh issue view, git fetch upstream) still pass. See CLAUDE.md "Upstream repo".
$command = ([Console]::In.ReadToEnd() | ConvertFrom-Json).tool_input.command
if ($command -notmatch 'igorsyrbu') { exit 0 }
$write = 'git\s+push' +
    '|gh\s+(pr|issue)\s+(create|comment|review|merge|edit|close|reopen|ready|delete|transfer|lock|unlock|pin|unpin|develop)' +
    '|gh\s+api\b.*(-X|--method)\s*["'']?(POST|PUT|PATCH|DELETE)' +
    '|gh\s+api\b.*\s(-f|-F|--field|--raw-field|--input)\s' +  # gh api sends a POST when given fields
    '|gh\s+repo\s+(fork|sync|edit|delete|rename|archive)' +
    '|gh\s+(release|label)\s+(create|upload|delete|edit|clone)'
if ($command -match $write) {
    [Console]::Error.WriteLine('Blocked: this would write to the upstream repo igorsyrbu/openboard, which is read-only for this project (CLAUDE.md). Only the maintainer can lift this, in that message.')
    exit 2
}
exit 0
