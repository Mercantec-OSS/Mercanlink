<?php
// The gateway is the only listener outside the shared loopback namespace.
$_SERVER['HTTPS'] = 'on';
$_SERVER['HTTP_HOST'] = getenv('PUBLIC_HOST');
$_SERVER['SERVER_PORT'] = '443';
$servers = ['DEV' => 'ml-dev', 'PROD' => 'ml-prod'];
function reject(): never {
    http_response_code(400);
    exit('Ugyldig database eller bruger.');
}
if (isset($_POST['auth'])) {
    $auth = &$_POST['auth'];
    if (!is_array($auth) || !is_string($auth['server'] ?? null) || !isset($servers[$auth['server']])) reject();
    $auth['driver'] = 'pgsql';
    $auth['db'] = 'appdb';
    unset($auth['permanent']);
}
foreach ([$_POST['auth']['username'] ?? null, $_GET['username'] ?? null] as $user) {
    if ($user !== null && (!is_string($user) || !preg_match('/^dev_[a-z][a-z0-9_]{1,39}$/D', $user))) reject();
}
if (isset($_GET['username']) && !isset($_GET['pgsql'])) reject();
if (isset($_GET['pgsql']) && (!is_string($_GET['pgsql']) || !isset($servers[$_GET['pgsql']]))) reject();
if (isset($_GET['db']) && $_GET['db'] !== 'appdb') reject();
foreach (['server','sqlite','sqlite2','oracle','mssql','mongo','elastic','clickhouse','firebird','simpledb'] as $driver)
    if (isset($_GET[$driver])) reject();

function adminer_object() {
    return new class extends Adminer\Adminer {
        function name() {
            return 'Mercanlink · ' . (Adminer\SERVER === 'PROD' ? 'PROD · Kun læsning' : (Adminer\SERVER === 'DEV' ? 'DEV' : 'Adminer'));
        }
        function credentials() {
            global $servers;
            if (Adminer\DRIVER !== 'pgsql' || !isset($servers[Adminer\SERVER])) reject();
            return [$servers[Adminer\SERVER], $_GET['username'], Adminer\get_password()];
        }
        function database() { return 'appdb'; }
        function databases($flush = true) { return ['appdb']; }
        function connectSsl() { return ['mode' => 'verify-full']; }
        function loginForm() {
            $prod = Adminer\SERVER === 'PROD' ? ' selected' : '';
            echo '<table class="layout"><tr><th>Database<td><select name="auth[server]">
                <option value="DEV">DEV · Udvikling</option>
                <option value="PROD"' . $prod . '>PROD · Kun læsning</option></select>
                <tr><th>Brugernavn<td><input name="auth[username]" autocomplete="username" required>
                <tr><th>Adgangskode<td><input type="password" name="auth[password]" autocomplete="current-password" required>
                </table><input type="hidden" name="auth[driver]" value="pgsql">
                <input type="hidden" name="auth[db]" value="appdb"><p><input type="submit" value="Log ind">';
        }
    };
}
require '/var/www/html/adminer.php';
