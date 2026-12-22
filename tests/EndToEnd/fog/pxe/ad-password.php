<?php
// Lit le mot de passe de jonction comme le fait FOG pour son client : réponse « hostnamechanger » d'un hôte dont la clé est
// approuvée, et réglage par défaut. Usage : php ad-password.php <racine web de FOG> <fichier du mot de passe attendu>
use FOG\Base\FOGBase;
use FOG\Client\HostnameChanger;
use FOG\Items\Host;

[, $web, $file] = $argv;
$_SERVER += ['REQUEST_URI' => '/fog/', 'HTTP_HOST' => '127.0.0.1', 'REMOTE_ADDR' => '127.0.0.1', 'REQUEST_METHOD' => 'GET'];
chdir("$web/management");
require "$web/commons/base.inc.php";
while (ob_get_level()) {
    ob_end_clean();
}
$expected = file_get_contents($file);
FOGBase::$Host = (new Host())->set('name', 'NTLIKE-AD')->load('name')->set('sec_vouched', 1);
$answer = (new ReflectionClass(HostnameChanger::class))->newInstanceWithoutConstructor()->json();
$checks = [
    'hôte' => $answer['ADPass'] === $expected && $answer['ADUser'] === 'essai.test\\jonction',
    'réglage' => FOGBase::decodeStoredText(FOGBase::getSetting('FOG_AD_DEFAULT_PASSWORD')) === $expected,
];
foreach ($checks as $name => $valid) {
    echo "Mot de passe de jonction ($name) : ", $valid ? 'correct' : 'altéré', "\n";
}
exit(in_array(false, $checks, true) ? 1 : 0);
