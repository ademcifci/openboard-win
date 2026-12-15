<?php
declare(strict_types=1);
// CLI only. Creates a throwaway store in the supplied private directory.
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }
function result(array $report, int $code): never { echo json_encode($report, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES) . PHP_EOL; exit($code); }
function under(string $path, string $root): bool {
    $path = rtrim($path, '/\\'); $root = rtrim($root, '/\\');
    if (DIRECTORY_SEPARATOR === '\\') { $path = strtolower($path); $root = strtolower($root); }
    return $path === $root || str_starts_with($path, $root . DIRECTORY_SEPARATOR);
}
function run_process(array $command, string $input, ?array $environment = null): array {
    $stdin = tmpfile(); $stdout = tmpfile(); $stderr = tmpfile();
    if ($stdin === false || $stdout === false || $stderr === false) return [false, ''];
    if (fwrite($stdin, $input) !== strlen($input) || !fflush($stdin) || !rewind($stdin)) {
        fclose($stdin); fclose($stdout); fclose($stderr); return [false, ''];
    }
    $pipes = [];
    $process = @proc_open($command, [0 => $stdin, 1 => $stdout, 2 => $stderr], $pipes, null, $environment, ['bypass_shell' => true]);
    if (!is_resource($process)) { fclose($stdin); fclose($stdout); fclose($stderr); return [false, '']; }
    $deadline = microtime(true) + 15;
    do {
        $status = proc_get_status($process);
        if (!$status['running']) break;
        usleep(20000);
    } while (microtime(true) < $deadline);
    $timedOut = $status['running'];
    if ($timedOut) proc_terminate($process);
    $closed = proc_close($process);
    $exit = $status['exitcode'] >= 0 ? $status['exitcode'] : $closed;
    $size = fstat($stdout)['size'] ?? 1024 * 1024 + 1;
    rewind($stdout);
    $output = $size <= 1024 * 1024 ? stream_get_contents($stdout, 1024 * 1024) : false;
    // Do not display stderr because it may include private paths.
    fclose($stdin); fclose($stdout); fclose($stderr);
    return [$exit === 0 && !$timedOut && $output !== false, is_string($output) ? $output : ''];
}
$report = ['php_version' => PHP_VERSION, 'php_at_least_8_1' => PHP_VERSION_ID >= 80100,
    'proc_open_available' => function_exists('proc_open'), 'sqlite3_extension_available' => class_exists('SQLite3'),
    'cli_memory_limit' => ini_get('memory_limit'), 'cli_max_execution_time' => ini_get('max_execution_time'),
    'binary_runs' => false, 'temporary_files_private' => 'not tested', 'sqlite_cross_process_locking' => 'not tested', 'ready' => false];
if ($argc !== 4) { $report['usage'] = 'php host-check.php <openboard-binary> <private-directory> <web-root>'; result($report, 2); }
[$script, $binaryArg, $privateArg, $rootArg] = $argv;
$binary = realpath($binaryArg); $private = realpath($privateArg); $root = realpath($rootArg);
$privateMode = $private ? fileperms($private) : false;
if (!$report['php_at_least_8_1'] || !$report['proc_open_available'] || !$binary || !is_file($binary) || !is_executable($binary)
    || !$private || !is_dir($private) || !is_writable($private) || !$root || !is_dir($root)
    || $privateMode === false || (DIRECTORY_SEPARATOR !== '\\' && ($privateMode & 0077) !== 0)
    || under($binary, $root) || under($private, $root)) {
    $report['error'] = 'Check PHP, the executable, and that the writable private directory and binary are outside the web root.';
    result($report, 1);
}
$dir = $private . DIRECTORY_SEPARATOR . '.openboard-check-' . bin2hex(random_bytes(12));
if (!mkdir($dir, 0700)) { $report['error'] = 'Could not create a temporary test directory.'; result($report, 1); }
try {
    $temporary = tmpfile();
    $temporaryPath = $temporary !== false ? realpath(stream_get_meta_data($temporary)['uri'] ?? '') : false;
    $mode = $temporaryPath !== false ? fileperms($temporaryPath) : false;
    $outsideRoot = $temporaryPath !== false && $mode !== false && !under($temporaryPath, $root);
    $report['temporary_files_private'] = !$outsideRoot ? 'failed'
        : (DIRECTORY_SEPARATOR === '\\' ? 'Windows ACL not checked' : (($mode & 0077) === 0 ? 'passed' : 'failed'));
    if ($temporary !== false) fclose($temporary);
    $store = $dir . DIRECTORY_SEPARATOR . 'test.sqlite';
    $environment = getenv();
    $environment['OPENBOARD_SETUP_SECRET'] = 'temporary host check setup secret';
    $request = json_encode(['method' => 'GET', 'path' => '/v1/devices', 'bearer' => null, 'body' => '']);
    [$ran, $output] = run_process([$binary, '--store', $store, 'sync', 'http'], $request, $environment);
    $response = json_decode($output, true);
    $report['binary_runs'] = $ran && is_array($response) && ($response['status'] ?? null) === 401;
    if ($report['binary_runs'] && $report['sqlite3_extension_available']) {
        $db = new SQLite3($store);
        $db->busyTimeout(500);
        if ($db->exec('BEGIN IMMEDIATE')) {
            $code = '$db = new SQLite3($argv[1]); $db->busyTimeout(300); $ok = @$db->exec("BEGIN IMMEDIATE"); if ($ok) { $db->exec("ROLLBACK"); exit(1); } exit(0);';
            [$locked, $_] = run_process([PHP_BINARY, '-r', $code, $store], '');
            $db->exec('ROLLBACK');
            $report['sqlite_cross_process_locking'] = $locked ? 'passed' : 'failed';
        } else $report['sqlite_cross_process_locking'] = 'failed';
        $db->close();
    }
    $report['ready'] = $report['binary_runs'] && $report['temporary_files_private'] === 'passed' && $report['sqlite_cross_process_locking'] === 'passed';
    $report['note'] = 'This checks the CLI environment on one host and filesystem. Check web-server temp permissions, time and process limits separately; do not share the SQLite store across hosts.';
} catch (Throwable $error) {
    $report['error'] = 'The temporary host check could not complete.';
} finally {
    foreach (scandir($dir) ?: [] as $name) {
        if ($name !== '.' && $name !== '..' && is_file($dir . DIRECTORY_SEPARATOR . $name)) @unlink($dir . DIRECTORY_SEPARATOR . $name);
    }
    @rmdir($dir);
}
result($report, $report['ready'] ? 0 : 1);
