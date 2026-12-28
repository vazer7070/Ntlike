<?php
// @@HEADER@@
namespace FOG\Plugins\Ntlike\Hooks;

/**
 * Finit l'inscription automatique d'un poste d'apres les regles des presets (config/rules) : nom, domaine, OU, disque.
 * Une regle ne contient aucun secret : le compte de jonction est celui des reglages de FOG.
 */
class NtlikeRegistration extends \FOG\Base\Hook
{
    public $name = 'NtlikeRegistration';
    public $description = 'Nom et domaine des postes inscrits';
    public $active = true;
    public $node = 'ntlike';

    public function __construct()
    {
        parent::__construct();
        $this->registerInstalled([['HOST_REGISTER', 'registered']]);
    }

    /** Un incident ne doit jamais arreter l'inscription : FOG garde alors ce qu'il a enregistre. */
    public function registered($arguments)
    {
        try {
            $host = $arguments['Host'] ?? null;
            // Inscription complete : le nom et le domaine ont ete saisis sur le poste.
            if (!is_object($host) || !$host->isValid() || isset($_POST['advanced'])) {
                return;
            }
            $rule = $this->ruleFor($host);
            if (null !== $rule) {
                $this->apply($host, $rule);
            }
        } catch (\Throwable $e) {
            error_log('NTLike: ' . $e->getMessage());
        }
    }

    private function apply($host, array $rule)
    {
        $id = (int) $host->get('id');
        $before = (string) $host->get('name');
        $notes = [];
        $problem = '';
        $reference = '';
        $known = $this->addresses($host);
        if ('' !== $rule['pattern']) {
            $reference = $this->reference($known, $rule['ignored']);
            $serial = $this->serial();
            list($name, $problem) = $this->computeName($rule['pattern'], $rule['strict'], $reference, $serial);
            if ('' === $problem) {
                $owner = $this->ownerOf($name);
                if ($owner > 0 && $owner !== $id) {
                    $problem = $name . ' appartient deja a l\'hote ' . $owner;
                } elseif (!$host->isHostnameSafe($name)) {
                    $problem = $name . ' est refuse par FOG';
                }
            }
            if ('' === $problem) {
                $host->set('name', $name);
            } else {
                $host->set('description', self::MARK . $problem . '. ' . $host->get('description'));
            }
        }

        // Sans nom sur, aucun compte d'ordinateur ne doit etre cree.
        if ($rule['join'] && '' === $problem) {
            $this->join($host, $rule);
            $notes[] = 'domaine ' . $host->get('ADDomain');
        }
        if ($rule['enforce'] && '' === $problem) {
            $host->set('enforce', 1);
        }
        if ('' !== $rule['disk']) {
            $host->set('kernelDevice', $rule['disk']);
            $notes[] = 'disque ' . $rule['disk'];
        }
        if ('' !== $rule['arguments']) {
            // Un argument du meme nom est remplace, les autres restent.
            $words = function ($text) { return preg_split('/\s+/', (string) $text, -1, PREG_SPLIT_NO_EMPTY); };
            $name = function ($word) { return explode('=', $word, 2)[0]; };
            $given = array_map($name, $words($rule['arguments']));
            $kept = array_filter($words($host->get('kernelArgs')), function ($word) use ($name, $given) { return !in_array($name($word), $given, true); });
            $host->set('kernelArgs', implode(' ', array_merge($kept, $words($rule['arguments']))));
            $notes[] = 'arguments ' . $rule['arguments'];
        }

        try {
            $saved = $host->save();
        } catch (\Exception $e) {
            // Deux postes inscrits au meme instant : la base refuse le second nom.
            $saved = false;
        }
        if (!$saved) {
            $problem = 'enregistrement refuse';
            $host->load();
            $host->set('name', $before);
            $host->set('useAD', '0');
            $host->set('description', self::MARK . $problem . '. ' . $host->get('description'));
            $host->save();
        }
        if ('' !== $reference) {
            $this->markDocks($host, $known, $reference, $rule['ignored']);
        }
        error_log(
            sprintf(
                'NTLike: hote %d, regle %s, %s%s',
                $id,
                $rule['id'],
                '' === $problem ? $before . ' -> ' . $host->get('name') : 'a renommer : ' . $problem,
                count($notes) ? ', ' . implode(', ', $notes) : ''
            )
        );
    }

    /** Debut de la description d'un poste dont le nom reste a donner. */
    const MARK = '[NTLike] a renommer : ';

    /** Regle du preset qui publie l'image du poste ; sinon celle qui cite cette image, puis celle d'un de ses groupes. */
    private function ruleFor($host)
    {
        $files = (array) glob(dirname(__DIR__, 2) . '/config/rules/*.php');
        sort($files);
        if (!count($files)) {
            return null;
        }
        $image = (int) $host->get('imageID') > 0 ? strtolower((string) $host->getImageName()) : '';
        $groups = [];
        foreach ((array) $host->get('groups') as $id) {
            if ((int) $id > 0) {
                $groups[] = strtolower((string) (new \FOG\Items\Group($id))->get('name'));
            }
        }
        $chosen = null;
        $best = 2;
        foreach ($files as $file) {
            $rule = include $file;
            if (!is_array($rule) || empty($rule['enabled'])) {
                continue;
            }
            $rule += ['pattern' => '', 'strict' => true, 'ignored' => [], 'image' => '', 'images' => [], 'groups' => [], 'join' => false,
                'domain' => '', 'ou' => '', 'enforce' => false, 'disk' => '', 'arguments' => ''];
            $rule['id'] = basename($file, '.php');
            if ('' !== $image && $image === strtolower($rule['image'])) {
                return $rule;
            }
            if ('' !== $image && in_array($image, array_map('strtolower', $rule['images']), true)) {
                $rank = 0;
            } elseif (count(array_intersect($groups, array_map('strtolower', $rule['groups'])))) {
                $rank = 1;
            } else {
                continue;
            }
            if ($rank < $best) {
                $best = $rank;
                $chosen = $rule;
            }
        }
        return $chosen;
    }

    /** Compte et mot de passe viennent des reglages chiffres de FOG. */
    private function join($host, array $rule)
    {
        list($domain, $units, $password, $user) = self::getSetting(
            ['FOG_AD_DEFAULT_DOMAINNAME', 'FOG_AD_DEFAULT_OU', 'FOG_AD_DEFAULT_PASSWORD', 'FOG_AD_DEFAULT_USER']
        );
        $unit = $rule['ou'];
        if ('' === $unit) {
            $units = explode('|', (string) $units);
            $marked = array_values(array_filter($units, function ($text) { return false !== strpos($text, ';'); }));
            $unit = str_replace(';', '', count($marked) ? $marked[0] : $units[0]);
        }
        $host->setAD(1, '' !== $rule['domain'] ? $rule['domain'] : (string) $domain, $unit, (string) $user, (string) $password, true, true, (string) $host->get('productKey'));
    }

    /** Adresses donnees par le poste, la principale d'abord, en chiffres majuscules. */
    private function addresses($host)
    {
        $all = array_merge([(string) $host->get('mac')], (array) self::$requestMacs, (array) $host->getMyMacs());
        $found = [];
        foreach ($all as $mac) {
            $digits = strtoupper(preg_replace('/[^0-9A-Fa-f]/', '', (string) $mac));
            if (12 === strlen($digits) && strlen(str_replace($digits[0], '', $digits))) {
                $found[$digits] = true;
            }
        }
        return array_map('strval', array_keys($found));
    }

    /** Adresse qui nomme le poste. 02:... est fabriquee par FOG pour un poste inscrit derriere un dock partage. */
    private function reference(array $known, array $ignored)
    {
        foreach ($known as $digits) {
            if (!$this->isIgnored($digits, $ignored) && $digits !== $this->synthetic($known)) {
                return $digits;
            }
        }
        return '';
    }

    private function synthetic(array $known)
    {
        $first = $known[0] ?? '';
        $asked = [];
        foreach ((array) self::$requestMacs as $mac) {
            $asked[] = strtoupper(preg_replace('/[^0-9A-Fa-f]/', '', (string) $mac));
        }
        return 0 === strpos($first, '02') && !in_array($first, $asked, true) ? $first : '';
    }

    private function isIgnored($digits, array $ignored)
    {
        foreach ($ignored as $prefix) {
            if (0 === strpos($digits, (string) $prefix)) {
                return true;
            }
        }
        return false;
    }

    /** L'adresse qui nomme le poste devient la principale ; celles des docks ne servent plus a l'imagerie ni a l'agent. */
    private function markDocks($host, array $known, $reference, array $ignored)
    {
        $format = function ($digits) { return strtolower(implode(':', str_split($digits, 2))); };
        $mine = array_map(function ($mac) { return strtolower((string) $mac); }, (array) $host->getMyMacs());
        $docks = [];
        foreach ($known as $digits) {
            if ($this->isIgnored($digits, $ignored) && in_array($format($digits), $mine, true)) {
                $docks[] = $format($digits);
            }
        }
        if (!count($docks) || !in_array($format($reference), $mine, true)) {
            return;
        }
        $manager = new \FOG\Managers\MACAddressAssociationManager();
        if (strtolower((string) $host->get('mac')) !== $format($reference)) {
            $manager->update(['hostID' => $host->get('id')], '', ['primary' => 0]);
            $manager->update(['hostID' => $host->get('id'), 'mac' => $format($reference)], '', ['primary' => 1]);
        }
        $manager->update(['hostID' => $host->get('id'), 'mac' => $docks], '', ['imageIgnore' => 1, 'clientIgnore' => 1]);
        $host->load();
    }

    private function serial()
    {
        // FOG a deja decode les champs recus.
        $text = preg_replace('/[^0-9A-Za-z]/', '', html_entity_decode((string) ($_POST['sysserial'] ?? '')));
        $generic = @@PLACEHOLDERS@@;
        if ('' === $text || '' === str_ireplace($text[0], '', $text) || in_array(strtolower($text), $generic, true)) {
            return '';
        }
        return $text;
    }

    private function ownerOf($name)
    {
        $ids = (array) \FOG\Router\Route::getIds('host', ['name' => $name]);
        return (int) array_shift($ids);
    }

    /** Memes regles que le script de nommage de Windows. Rend [nom, probleme]. */
    private function computeName($pattern, $strict, $address, $serial)
    {
        preg_match_all('/\{(SERIAL|MAC|RANDOM)(?::(\d+))?\}/i', $pattern, $tokens, PREG_SET_ORDER | PREG_OFFSET_CAPTURE);
        $room = 15 - strlen($pattern);
        $open = 0;
        foreach ($tokens as $token) {
            $room += strlen($token[0][0]);
            if (isset($token[2])) {
                $room -= (int) $token[2][0];
            } elseif ('RANDOM' === strtoupper($token[1][0])) {
                $room -= @@RANDOM@@;
            } else {
                $open++;
            }
        }
        if ($open > 0) {
            $room = max(1, (int) floor($room / $open));
        }
        $name = '';
        $position = 0;
        foreach ($tokens as $token) {
            $name .= substr($pattern, $position, $token[0][1] - $position);
            $position = $token[0][1] + strlen($token[0][0]);
            $kind = strtoupper($token[1][0]);
            if ('RANDOM' === $kind) {
                $letters = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
                for ($i = isset($token[2]) ? (int) $token[2][0] : @@RANDOM@@; $i > 0; $i--) {
                    $name .= $letters[random_int(0, strlen($letters) - 1)];
                }
                continue;
            }
            $value = 'MAC' === $kind ? $address : $serial;
            if ('' === $value) {
                $value = $strict ? '' : ('MAC' === $kind ? $serial : $address);
                if ('' === $value) {
                    return ['', 'MAC' === $kind ? 'adresse absente ou ignoree' : 'numero de serie absent ou generique'];
                }
            }
            $length = isset($token[2]) ? (int) $token[2][0] : $room;
            $name .= strlen($value) > $length ? substr($value, -$length) : $value;
        }
        $name .= substr($pattern, $position);

        $name = trim(substr(preg_replace('/[^A-Z0-9-]/', '', strtoupper($name)), 0, 15), '-');
        if ('' === $name || ctype_digit($name)) {
            $name = 'PC' . substr($name, -13);
        }
        $reserved = @@RESERVED@@;
        if (strlen($name) < 2 || in_array($name, $reserved, true)) {
            $name = 'PC-' . $name;
        }
        return [$name, ''];
    }
}
