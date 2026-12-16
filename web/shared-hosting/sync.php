<?php
declare(strict_types=1);
ini_set('display_errors', '0');

// Deploy outside the asset build and route only /v1/* to this file. Configuration is supplied by the web server.
const MAX_REQUEST = 8 * 1024 * 1024;
const MAX_RESPONSE = 24 * 1024 * 1024;

function answer(int $status, array $body): never {
    http_response_code($status);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    header('X-Content-Type-Options: nosniff');
    echo json_encode($body, JSON_INVALID_UTF8_SUBSTITUTE);
    exit;
}
function fail(int $status, string $code, string $message): never {
    answer($status, ['error' => ['code' => $code, 'message' => $message]]);
}
function within(string $path, string $root): bool {
    $path = rtrim($path, '/\\');
    $root = rtrim($root, '/\\');
    if (DIRECTORY_SEPARATOR === '\\') { $path = strtolower($path); $root = strtolower($root); }
    return $path === $root || str_starts_with($path, $root . DIRECTORY_SEPARATOR);
}

$secure = !empty($_SERVER['HTTPS']) && strtolower((string) $_SERVER['HTTPS']) !== 'off';
$localTest = getenv('OPENBOARD_ALLOW_INSECURE_LOOPBACK') === '1'
    && in_array($_SERVER['REMOTE_ADDR'] ?? '', ['127.0.0.1', '::1'], true)
    && in_array($_SERVER['SERVER_NAME'] ?? '', ['127.0.0.1', 'localhost', '::1'], true);
if (!$secure && !$localTest) fail(403, 'https_required', 'Use HTTPS to access this server.');
$path = parse_url($_SERVER['REQUEST_URI'] ?? '', PHP_URL_PATH);
// Hosted in a subfolder (https://host/openboard/): drop that folder, the directory of this script, before matching.
$folder = rtrim(str_replace('\\', '/', dirname($_SERVER['SCRIPT_NAME'] ?? '/')), '/');
if (is_string($path) && $folder !== '' && str_starts_with($path, $folder . '/')) $path = substr($path, strlen($folder));
if (!is_string($path) || !preg_match('~^/v1/(?:claim|login|sync|devices(?:/[A-Za-z0-9-]+)?|totp/rotate|status)$~D', $path)) {
    fail(404, 'not_found', 'There is nothing at that address.');
}
if (!function_exists('proc_open')) fail(503, 'unavailable', 'The server cannot start the sync process.');
$binary = getenv('OPENBOARD_BINARY') ?: '';
$store = getenv('OPENBOARD_STORE') ?: '';
$secret = getenv('OPENBOARD_SETUP_SECRET') ?: '';
// A host that cannot set private environment variables keeps the secret in a file next to the binary (outside the web root, mode 0600).
if ($secret === '' && $binary !== '' && is_file(dirname($binary) . '/setup-secret')) $secret = trim((string) file_get_contents(dirname($binary) . '/setup-secret'));
$root = realpath($_SERVER['DOCUMENT_ROOT'] ?? '');
$binaryPath = realpath($binary);
$storeParent = $store !== '' ? realpath(dirname($store)) : false;
$storePath = $store !== '' && file_exists($store) ? realpath($store) : $storeParent;
$privateMode = $storeParent ? fileperms($storeParent) : false;
if (!$root || !$binaryPath || !is_file($binaryPath) || !is_executable($binaryPath) || !$storeParent || !$storePath
    || $privateMode === false || within($binaryPath, $root) || within($storeParent, $root) || within($storePath, $root)
    || !within($storePath, $storeParent) || (DIRECTORY_SEPARATOR !== '\\' && ($privateMode & 0077) !== 0)
    || (DIRECTORY_SEPARATOR === '\\' && !$localTest && getenv('OPENBOARD_WINDOWS_ACL_CHECKED') !== '1') || ($secret !== '' && strlen($secret) < 20)) { // no secret is allowed: a claimed server no longer needs one
    fail(503, 'configuration', 'The server configuration is incomplete or unsafe.');
}
$declared = $_SERVER['CONTENT_LENGTH'] ?? null;
if ($declared !== null && (!ctype_digit((string) $declared) || (int) $declared > MAX_REQUEST)) {
    fail(413, 'too_large', 'Request body is too large.');
}
$input = fopen('php://input', 'rb');
$body = $input === false ? false : stream_get_contents($input, MAX_REQUEST + 1);
if ($input !== false) fclose($input);
if ($body === false) fail(400, 'bad_request', 'Could not read the request body.');
if (strlen($body) > MAX_REQUEST) fail(413, 'too_large', 'Request body is too large.');
// With no setup secret nobody can claim the server; delete setup-secret once it is claimed.
if ($secret === '' && $path === '/v1/claim') fail(403, 'refused', 'Setting up is turned off on this server: it has no setup secret.');
$bearer = null;
$authorization = $_SERVER['HTTP_AUTHORIZATION'] ?? '';
if (preg_match('/^Bearer ([^\s]+)$/iD', $authorization, $matches)) $bearer = $matches[1];
try {
    $request = json_encode(['method' => $_SERVER['REQUEST_METHOD'] ?? '', 'path' => $path, 'bearer' => $bearer, 'body' => $body, 'client' => $_SERVER['REMOTE_ADDR'] ?? ''], JSON_THROW_ON_ERROR);
} catch (JsonException $error) {
    fail(400, 'bad_request', 'Request body must be UTF-8.');
}
$stdin = tmpfile(); $stdout = tmpfile(); $errors = tmpfile();
if ($stdin === false || $stdout === false || $errors === false) fail(503, 'unavailable', 'The server cannot start the sync process.');
foreach ([$stdin, $stdout, $errors] as $file) {
    $temporaryPath = realpath(stream_get_meta_data($file)['uri'] ?? '');
    $mode = $temporaryPath !== false ? fileperms($temporaryPath) : false;
    if ($temporaryPath === false || $mode === false || within($temporaryPath, $root) || (DIRECTORY_SEPARATOR !== '\\' && ($mode & 0077) !== 0)) {
        fclose($stdin); fclose($stdout); fclose($errors);
        fail(503, 'configuration', 'The server temporary directory is not private.');
    }
}
$written = 0;
while ($written < strlen($request)) {
    $count = fwrite($stdin, substr($request, $written));
    if ($count === false || $count === 0) break;
    $written += $count;
}
if ($written !== strlen($request) || !fflush($stdin) || !rewind($stdin)) {
    fclose($stdin); fclose($stdout); fclose($errors);
    fail(503, 'unavailable', 'The server cannot prepare the sync request.');
}
$pipes = [];
// Apache SetEnv reaches getenv() but not the real process environment the child inherits.
$process = @proc_open([$binaryPath, '--store', $store, 'sync', 'http'], [0 => $stdin, 1 => $stdout, 2 => $errors], $pipes, null, ['OPENBOARD_SETUP_SECRET' => $secret] + getenv(), ['bypass_shell' => true]);
if (!is_resource($process)) { fclose($stdin); fclose($stdout); fclose($errors); fail(503, 'unavailable', 'The server cannot start the sync process.'); }
$deadline = microtime(true) + 30;
do {
    $status = proc_get_status($process);
    if (!$status['running']) break;
    usleep(20000);
} while (microtime(true) < $deadline);
$timedOut = $status['running'];
if ($timedOut) proc_terminate($process);
$closed = proc_close($process);
$exit = $status['exitcode'] >= 0 ? $status['exitcode'] : $closed;
$size = fstat($stdout)['size'] ?? MAX_RESPONSE + 1;
rewind($stdout);
$output = $size <= MAX_RESPONSE ? stream_get_contents($stdout, MAX_RESPONSE + 1) : false;
fclose($stdin); fclose($stdout); fclose($errors);
if ($timedOut || $output === false || strlen($output) > MAX_RESPONSE || $exit !== 0) {
    fail(503, 'unavailable', 'The sync process did not complete.');
}
try { $response = json_decode($output, true, 32, JSON_THROW_ON_ERROR); }
catch (JsonException $error) { fail(503, 'unavailable', 'The sync process returned an invalid response.'); }
if (!is_array($response) || !is_int($response['status'] ?? null) || !is_string($response['body'] ?? null)
    || $response['status'] < 200 || $response['status'] > 599) {
    fail(503, 'unavailable', 'The sync process returned an invalid response.');
}
http_response_code($response['status']);
header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-store');
header('X-Content-Type-Options: nosniff');
echo $response['body'];
