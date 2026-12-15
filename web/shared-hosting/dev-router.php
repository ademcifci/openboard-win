<?php
// Development only: php -S 127.0.0.1:8787 -t web/app/dist web/shared-hosting/dev-router.php
// With OPENBOARD_TEST_PREFIX=/openboard it serves the built app and sync.php under that folder instead, like a host
// that puts the site in a subfolder; nothing outside the folder is served.
$path = parse_url($_SERVER['REQUEST_URI'] ?? '', PHP_URL_PATH);
$prefix = rtrim((string) getenv('OPENBOARD_TEST_PREFIX'), '/');
if ($prefix === '') {
    if (is_string($path) && str_starts_with($path, '/v1/')) {
        require __DIR__ . '/sync.php';
        return true;
    }
    return false;
}
if ($path === $prefix) { header('Location: ' . $prefix . '/', true, 301); return true; }
if (!is_string($path) || !str_starts_with($path, $prefix . '/')) { http_response_code(404); return true; }
$rest = substr($path, strlen($prefix));
if (str_starts_with($rest, '/v1/')) {
    $_SERVER['SCRIPT_NAME'] = $prefix . '/sync.php';
    require __DIR__ . '/sync.php';
    return true;
}
$file = realpath($_SERVER['DOCUMENT_ROOT'] . ($rest === '/' ? '/index.html' : $rest));
$root = realpath($_SERVER['DOCUMENT_ROOT']);
if ($file === false || !is_file($file) || !str_starts_with($file, $root . DIRECTORY_SEPARATOR)) { http_response_code(404); return true; }
$types = ['html' => 'text/html', 'js' => 'text/javascript', 'css' => 'text/css', 'wasm' => 'application/wasm', 'json' => 'application/json', 'svg' => 'image/svg+xml'];
header('Content-Type: ' . ($types[pathinfo($file, PATHINFO_EXTENSION)] ?? 'application/octet-stream'));
readfile($file);
return true;
