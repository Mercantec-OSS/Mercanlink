<?php
// Only the portal gateway can reach this loopback listener. It authorizes
// each request and replaces the X-Portal headers before forwarding it.
$_SERVER['HTTPS'] = 'on';
$_SERVER['HTTP_HOST'] = getenv('PUBLIC_HOST');
$_SERVER['SERVER_PORT'] = '443';
ini_set('session.use_strict_mode', '1');
ini_set('session.use_only_cookies', '1');
unset($_COOKIE['adminer_permanent'], $_COOKIE['adminer_key']);

function reject(): never {
    http_response_code(403);
    exit('Adgang afvist. <a href="/">Tilbage til databaser</a>');
}

$target = $_SERVER['HTTP_X_PORTAL_TARGET'] ?? '';
$database = $_SERVER['HTTP_X_PORTAL_DATABASE'] ?? '';
$cluster = $_SERVER['HTTP_X_PORTAL_CLUSTER'] ?? '';
$session = $_SERVER['HTTP_X_PORTAL_SESSION'] ?? '';
$hosts = [
    'dev'  => 'ml-dev',
    'prod' => 'ml-prod',
    'lab'  => 'pg-lab.mercantec.tech:25432',
    'demo' => 'pg-demo.mercantec.tech:15432',
];
if (!isset($hosts[$cluster]) ||
    !preg_match('/^[a-z0-9-]+$/D', $target) ||
    !preg_match('/^[a-z0-9_]+$/D', $database) ||
    !preg_match('/^[a-f0-9]{64}$/D', $session) ||
    explode('?', $_SERVER['REQUEST_URI'], 2)[0] !== "/db/$target/") {
    reject();
}

if (isset($_POST['auth']) || isset($_GET['auth']) || isset($_GET['ext'])) reject();
foreach (['server', 'sqlite', 'sqlite2', 'oracle', 'mssql', 'mongo', 'elastic', 'clickhouse', 'firebird', 'simpledb'] as $driver) {
    if (isset($_GET[$driver])) reject();
}
foreach (['pgsql' => $target, 'username' => 'sso', 'db' => $database] as $key => $value) {
    if (isset($_GET[$key]) && $_GET[$key] !== $value) reject();
}
if (isset($_POST['logout'])) {
    header('Location: /', true, 303);
    exit;
}
if (isset($_GET['file'])) {
    if ($_POST || !in_array($_GET['file'], ['default.css', 'dark.css', 'functions.js', 'jush.js', 'logo.png'], true)) reject();
} elseif (!isset($_GET['pgsql'], $_GET['username'], $_GET['db'])) {
    if ($_POST) reject();
    header("Location: /db/$target/?pgsql=$target&username=sso&db=$database&ns=public", true, 303);
    exit;
}

$ca = match ($cluster) {
    'demo' => '/etc/ml/demo-ca.crt',
    'lab' => '/etc/ssl/certs/ca-certificates.crt',
    default => getenv('PGSSLROOTCERT'),
};
if (!$ca || !is_readable($ca) || !putenv("PGSSLROOTCERT=$ca")) reject();

function adminer_object() {
    global $target, $database, $cluster, $session, $hosts;
    // Keep SQL history and CSRF state isolated when another person uses this browser.
    $binding = hash('sha256', "$session/$cluster/$target/$database");
    if (($_SESSION['portal_binding'] ?? null) !== $binding) {
        $_SESSION = ['portal_binding' => $binding];
        session_regenerate_id(true);
    }
    // Adminer 5.5 requires a string for the selected login before invoking
    // credentials(). The session stores only this placeholder.
    $_SESSION['pwds']['pgsql'][$target]['sso'] = 'portal';
    $_SESSION['db']['pgsql'][$target]['sso'][$database] = true;
    return new class($target, $database, $cluster, $hosts[$cluster]) extends Adminer\Adminer {
        public function __construct(
            private readonly string $target,
            private readonly string $databaseName,
            private readonly string $cluster,
            private readonly string $host,
        ) {}

        function name() {
            return '<a href="/">← Databaser</a> · ' . strtoupper($this->cluster) . ' · ' . $this->databaseName;
        }

        function head($dark = null) {
            echo '<style>.logout{display:none}#menu h1{overflow-wrap:anywhere;white-space:normal}</style>';
            return parent::head($dark);
        }

        function credentials() {
            if (Adminer\DRIVER !== 'pgsql' || Adminer\SERVER !== $this->target ||
                Adminer\DB !== $this->databaseName || ($_GET['username'] ?? null) !== 'sso') reject();
            $password = trim((string) @file_get_contents("/run/ml/credentials/{$this->cluster}.password"));
            if ($password === '') reject();
            return [$this->host, "ml_web_{$this->cluster}", $password];
        }

        function database() { return $this->databaseName; }
        function databases($flush = true) { return [$this->databaseName]; }
        function connectSsl() { return ['mode' => 'verify-full']; }
        function loginForm() {
            echo '<p>Forbindelsen kunne ikke oprettes. <a href="/">Tilbage til databaser</a></p>';
        }
    };
}
require '/var/www/html/adminer.php';
