#!/usr/bin/env bash
# Démarre un serveur FOG jetable (interface web et API seulement : ni DHCP, ni TFTP, ni NFS), à l'écoute de 127.0.0.1.
#
#   start-fog.sh <dépôt fogproject> <dossier de travail>
#
# Écrit <dossier de travail>/fog.env, à charger avant les tests FogLiveServerTests. Arrêt : stop-fog.sh <dossier de travail>.
# Programmes nécessaires (Ubuntu) : mariadb-server, nginx, php8.3-fpm, php8.3-mysql, php8.3-bcmath, php8.3-curl, php8.3-xml ;
# pour l'envoi des snapins, FOG passe par SSH : lancé en root avec openssh-server et php8.3-ssh2, le script crée le compte local
# « fogproject » et un sshd réservé à 127.0.0.1. À n'utiliser que sur une machine d'essai jetable.
set -euo pipefail

source_dir=$(cd "$1" && pwd)
mkdir -p "$2"
work=$(cd "$2" && pwd)
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
db_port=${FOG_DB_PORT:-33306}
http_port=${FOG_HTTP_PORT:-8088}
https_port=${FOG_HTTPS_PORT:-8443}
ssh_port=${FOG_SSH_PORT:-2222}
account=$(id -un)
fpm=$(command -v php-fpm8.3 || command -v php-fpm8.4 || command -v php-fpm)
random() { head -c "$1" /dev/urandom | od -An -tx1 | tr -d ' \n'; }

mkdir -p "$work"/{db,run,tmp,pki,www,var/log/web,var/sessions,images/dev,snapins,tftp}
[ -d "$work/www/fog" ] || cp -r "$source_dir/packages/web" "$work/www/fog"
web="$work/www/fog"

# --- Secrets et certificats propres à cet essai -----------------------------------------------------------------------
[ -f "$work/run/db.password" ] || random 16 > "$work/run/db.password"
[ -f "$work/run/install.token" ] || random 24 > "$work/run/install.token"
db_password=$(cat "$work/run/db.password")
install_token=$(cat "$work/run/install.token")
storage_password=$(random 12) # un nœud de stockage sans mot de passe est « introuvable » pour l'API
if [ ! -f "$work/pki/server.crt" ]; then
    (cd "$work/pki"
        openssl req -x509 -newkey rsa:2048 -nodes -keyout ca.key -out ca.crt -days 30 -subj "/CN=FOG Server CA (essai)" \
            -addext "keyUsage=critical,keyCertSign,cRLSign"
        openssl req -newkey rsa:2048 -nodes -keyout server.key -out server.csr -subj "/CN=127.0.0.1"
        printf 'basicConstraints=CA:FALSE\nsubjectAltName=IP:127.0.0.1,DNS:localhost\nextendedKeyUsage=serverAuth\n' > server.ext
        openssl x509 -req -in server.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out server.crt -days 30 -extfile server.ext
    ) 2> "$work/run/openssl.log"
fi
mkdir -p "$web/management/other"
openssl x509 -in "$work/pki/ca.crt" -outform DER -out "$web/management/other/ca.cert.der"

# --- Configuration lue par FOG (constantes attendues par la version 1.8) ----------------------------------------------
cat > "$web/commons/config.class.php" <<PHP
<?php
class Config
{
    public function __construct()
    {
        \$constants = [
            'DATABASE_TYPE' => 'mysql', 'DATABASE_HOST' => '127.0.0.1;port=$db_port', 'DATABASE_NAME' => 'fog',
            'DATABASE_USERNAME' => 'fogmaster', 'DATABASE_PASSWORD' => '$db_password',
            'FOG_SCHEMA_INSTALL_TOKEN' => '$install_token',
            'UDPSENDERPATH' => '/usr/local/sbin/udp-sender', 'MULTICASTINTERFACE' => 'lo', 'UDPSENDER_MAXWAIT' => null,
            'STORAGE_FTP_USERNAME' => 'fogproject', 'TFTP_FTP_USERNAME' => 'fogproject', 'TFTP_FTP_PASSWORD' => '$storage_password',
        ];
        global \$node;
        if (\$node == 'schema') {
            \$constants += [
                'TFTP_HOST' => '127.0.0.1', 'TFTP_PXE_KERNEL_DIR' => '$web/service/ipxe/', 'TFTP_ROOT_DIR' => '$work/tftp',
                'PXE_KERNEL' => 'bzImage', 'PXE_KERNEL_RAMDISK' => 275000, 'USE_SLOPPY_NAME_LOOKUPS' => true,
                'MEMTEST_KERNEL' => 'mt86plus_x86_64', 'PXE_IMAGE' => 'init.xz',
                'STORAGE_HOST' => '127.0.0.1', 'STORAGE_FTP_PASSWORD' => '$storage_password', 'STORAGE_DATADIR' => '$work/images/',
                'STORAGE_DATADIR_CAPTURE' => '$work/images/dev', 'STORAGE_BANDWIDTHPATH' => '/fog/status/bandwidth.php',
                'STORAGE_INTERFACE' => 'lo', 'STORAGE_DEFAULT_CIDR' => '127.0.0.0/8', 'CAPTURERESIZEPCT' => 7,
                'WEB_HOST' => '127.0.0.1', 'WEB_ROOT' => '/fog/', 'WOL_HOST' => '127.0.0.1', 'WOL_PATH' => '//fog/wol/wol.php',
                'WOL_INTERFACE' => 'lo', 'SNAPINDIR' => '$work/snapins/', 'QUEUESIZE' => '10', 'CHECKIN_TIMEOUT' => 600,
                'USER_MINPASSLENGTH' => 4, 'NFS_ETH_MONITOR' => 'lo', 'UDPCAST_INTERFACE' => 'lo', 'UDPCAST_STARTINGPORT' => 63100,
                'FOG_MULTICAST_MAX_SESSIONS' => 64, 'FOG_JPGRAPH_VERSION' => '2.3', 'FOG_REPORT_DIR' => './reports/',
                'FOG_CAPTUREIGNOREPAGEHIBER' => true, 'FOG_THEME' => 'default/fog.css',
            ];
        }
        foreach (\$constants as \$name => \$value) { define(\$name, \$value); }
    }
}
PHP
printf "<?php\ndefine('FOG_BASE_DIR', '%s/var');\n" "$work" > "$web/commons/fogpaths.php"

# --- Base de données ---------------------------------------------------------------------------------------------------
if [ ! -d "$work/db/mysql" ]; then
    mariadb-install-db --no-defaults --user="$account" --datadir="$work/db" --auth-root-authentication-method=normal > "$work/run/install-db.log" 2>&1
fi
nohup "$(command -v mariadbd || echo /usr/sbin/mariadbd)" --no-defaults --user="$account" --datadir="$work/db" --bind-address=127.0.0.1 \
    --port="$db_port" --socket="$work/run/db.sock" --pid-file="$work/run/db.pid" > "$work/run/db.log" 2>&1 &
for _ in $(seq 1 60); do mariadb-admin --no-defaults -u root -S "$work/run/db.sock" ping > /dev/null 2>&1 && break; sleep 0.5; done
mariadb --no-defaults -u root -S "$work/run/db.sock" <<SQL
CREATE DATABASE IF NOT EXISTS fog;
CREATE OR REPLACE USER 'fogmaster'@'127.0.0.1' IDENTIFIED BY '$db_password';
GRANT ALL ON *.* TO 'fogmaster'@'127.0.0.1' WITH GRANT OPTION;
SQL

# --- PHP et serveur web --------------------------------------------------------------------------------------------------
root_option=(); [ "$(id -u)" = 0 ] && root_option=(-R)
cat > "$work/run/fpm.conf" <<CONF
[global]
error_log = $work/run/fpm.log
pid = $work/run/fpm.pid
[fog]
user = $account
group = $(id -gn)
listen = $work/run/fpm.sock
pm = static
pm.max_children = 6
php_admin_value[error_log] = $work/run/php-errors.log
php_admin_flag[log_errors] = on
php_admin_value[upload_max_filesize] = 3000M
php_admin_value[post_max_size] = 3000M
CONF
"$fpm" "${root_option[@]}" -D -y "$work/run/fpm.conf"
cat > "$work/run/nginx.conf" <<CONF
$([ "$(id -u)" = 0 ] && echo "user $account;")
worker_processes 2;
pid $work/run/nginx.pid;
error_log $work/run/nginx-error.log;
events { worker_connections 256; }
http {
  include /etc/nginx/mime.types;
  access_log $work/run/nginx-access.log;
  client_body_temp_path $work/tmp/body; proxy_temp_path $work/tmp/proxy; fastcgi_temp_path $work/tmp/fastcgi;
  uwsgi_temp_path $work/tmp/uwsgi; scgi_temp_path $work/tmp/scgi;
  server {
    listen 127.0.0.1:$http_port;
    listen 127.0.0.1:$https_port ssl;
    ssl_certificate $work/pki/server.crt;
    ssl_certificate_key $work/pki/server.key;
    root $work/www;
    index index.php;
    client_max_body_size 3000m;
    location ~ ^/fog/maintenance/ { return 404; }
    location ~ \.php\$ {
      try_files \$uri =404;
      fastcgi_pass unix:$work/run/fpm.sock;
      include /etc/nginx/fastcgi_params;
      fastcgi_param SCRIPT_FILENAME \$document_root\$fastcgi_script_name;
      fastcgi_read_timeout 600;
    }
    location ~ ^/fog/ { try_files \$uri \$uri/ /fog/api/index.php\$is_args\$args; }
  }
}
CONF
nginx -c "$work/run/nginx.conf"
for _ in $(seq 1 60); do curl -s -o /dev/null "http://127.0.0.1:$http_port/" && break; sleep 0.5; done

# --- Schéma puis identifiants --------------------------------------------------------------------------------------------
url="https://127.0.0.1:$https_port/fog"
curl -sS --fail-with-body --noproxy '*' --cacert "$work/pki/ca.crt" -X POST -H "X-Fog-Install-Token: $install_token" -d 'schemaupdate=1' \
    "$url/management/index.php?node=schema" | tee "$work/run/schema.json"
echo

# --- Nœud de stockage joignable par SSH (envoi des snapins) ---------------------------------------------------------------
snapins=non
if [ "$(id -u)" = 0 ] && [ -x /usr/sbin/sshd ] && php -m | grep -qi '^ssh2$'; then
    id fogproject > /dev/null 2>&1 || useradd --system --no-create-home --shell /bin/sh fogproject
    echo "fogproject:$storage_password" | chpasswd
    [ -f "$work/run/snapins.path" ] || mktemp -d /tmp/ntlike-fog-snapins.XXXXXX > "$work/run/snapins.path"
    snapin_dir=$(cat "$work/run/snapins.path")
    mkdir -p "$snapin_dir" /run/sshd
    chown fogproject "$snapin_dir"
    [ -f "$work/pki/ssh_host" ] || ssh-keygen -q -t rsa -b 2048 -N '' -f "$work/pki/ssh_host"
    cat > "$work/run/sshd.conf" <<CONF
Port $ssh_port
ListenAddress 127.0.0.1
HostKey $work/pki/ssh_host
PidFile $work/run/sshd.pid
AllowUsers fogproject
PasswordAuthentication yes
UsePAM no
Subsystem sftp internal-sftp
CONF
    /usr/sbin/sshd -f "$work/run/sshd.conf" -E "$work/run/sshd.log"
    mariadb --no-defaults -u root -S "$work/run/db.sock" fog -e \
        "UPDATE nfsGroupMembers SET ngmSshPort=$ssh_port, ngmSnapinPath='$snapin_dir', ngmUser='fogproject', ngmPass='$storage_password'"
    snapins=oui
fi

php "$here/new-credentials.php" "$web" > "$work/fog.env"
{
    echo "NTLIKE_FOG_URL=$url"
    echo "NTLIKE_FOG_HTTP_URL=http://127.0.0.1:$http_port/fog"
    echo "NTLIKE_FOG_CA_FINGERPRINT=$(openssl x509 -in "$work/pki/ca.crt" -noout -fingerprint -sha256 | cut -d= -f2 | tr -d :)"
    echo "NTLIKE_FOG_CA_CERTIFICATE=$work/pki/ca.crt"
    echo "NTLIKE_FOG_SNAPINS=$snapins"
} >> "$work/fog.env"
echo "Serveur FOG prêt : $url ($(curl -sS --noproxy '*' --cacert "$work/pki/ca.crt" "$url/api/v1/system/info" | sed -E 's/.*"version":"([^"]+)".*/version \1/'))"
