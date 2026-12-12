<?php
// Development only: php -S 127.0.0.1:8787 -t web/app/dist web/shared-hosting/dev-router.php
$path = parse_url($_SERVER['REQUEST_URI'] ?? '', PHP_URL_PATH);
if (is_string($path) && str_starts_with($path, '/v1/')) {
    require __DIR__ . '/sync.php';
    return true;
}
return false;
