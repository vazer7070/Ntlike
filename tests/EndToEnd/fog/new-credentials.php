<?php
// Crée les identifiants d'essai avec les classes de FOG : jeton porteur, client OAuth 2 et paire de jetons historique.
// Usage : php new-credentials.php <racine web de FOG>. La sortie est un fichier de variables d'environnement.
use FOG\Items\APIToken;
use FOG\Items\OAuthClient;
use FOG\Items\RoleUserAssociation;
use FOG\Items\User;

$web = $argv[1];
$_SERVER += ['REQUEST_URI' => '/fog/', 'HTTP_HOST' => '127.0.0.1', 'REMOTE_ADDR' => '127.0.0.1', 'REQUEST_METHOD' => 'GET'];
chdir("$web/management");
require "$web/commons/base.inc.php";
while (ob_get_level()) {
    ob_end_clean();
}
$suffix = date('YmdHis');

$bearer = APIToken::generate(1, "ntlike-$suffix");
$admin = new User(1);
$admin->set('api', 1)->set('token', bin2hex(random_bytes(32)))->save();

// Compte réservé à l'API : le client OAuth n'obtient que les droits cités.
$machine = (new User())->set('name', "ntlike-machine-$suffix")->set('password', bin2hex(random_bytes(16)))
    ->set('api', 1)->set('apionly', '1')->set('createdBy', 'fog');
$machine->save();
(new RoleUserAssociation())->set('name', "ntlike-$suffix")->set('roleID', 1)->set('userID', $machine->get('id'))->save();
$scopes = ['host.*', 'image.*', 'group.*', 'snapin.*', 'task.*'];
$client = OAuthClient::create((int)$machine->get('id'), "ntlike-$suffix", $scopes, 1);
if (!is_array($client)) {
    fwrite(STDERR, 'Client OAuth refusé par FOG : ' . var_export($client, true) . "\n");
    exit(1);
}

echo "NTLIKE_FOG_TOKEN=$bearer\n";
// L'interface de FOG affiche ces deux jetons encodés en base64, et l'API les attend sous cette forme.
echo 'NTLIKE_FOG_API_TOKEN=' . base64_encode(APIToken::getSetting('FOG_API_TOKEN')) . "\n";
echo 'NTLIKE_FOG_USER_TOKEN=' . base64_encode((new User(1))->get('token')) . "\n";
echo "NTLIKE_FOG_CLIENT_ID={$client['clientID']}\n";
echo "NTLIKE_FOG_CLIENT_SECRET={$client['secret']}\n";
