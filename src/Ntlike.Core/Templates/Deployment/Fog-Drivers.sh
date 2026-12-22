#!/bin/bash
# @@HEADER@@
# Inclus par fog.postdownload : ne jamais appeler exit ni changer une variable de FOS.
ntlikeDrivers() {
    local entries=(
@@MODELS@@
    )
    local source=@@DIRECTORY@@
    local names=() folders=() name="" value="" i=0 disk="" part="" parts="" fstype="" windows="" setup="" scripts="" target="" complete="" copied=0 line=""

    for name in system-product-name system-version system-sku-number baseboard-product-name; do
        read -r value <<< "$(dmidecode -s "$name" 2>/dev/null | grep -v '^#' | head -n 1 | tr -d '\r')"
        [[ -n $value ]] && names+=("${value,,}")
    done
    for ((i = 0; i < ${#entries[@]}; i += 3)); do
        value="${entries[i + 1],,}"
        for name in "${names[@]}"; do
            case ${entries[i]} in
                exact) [[ $name == "$value" ]] || continue ;;
                prefix) [[ $name == "$value"* ]] || continue ;;
                *) [[ $name == *"$value"* ]] || continue ;;
            esac
            folders+=("${entries[i + 2]}")
            break
        done
    done
    if [[ ${#folders[@]} -eq 0 ]]; then
        echo " * NTLike : aucun pilote pour ${names[0]:-ce modele}"
        return 0
    fi

    mkdir -p /ntfs >/dev/null 2>&1
    umount /ntfs >/dev/null 2>&1
    for disk in ${disks:-$hd}; do
        getPartitions "$disk"
        for part in $parts; do
            fsTypeSetting "$part"
            [[ $fstype == ntfs ]] || continue
            ntfs-3g -o remove_hiberfile,rw "$part" /ntfs >/dev/null 2>&1 || continue
            windows=$(find /ntfs -maxdepth 1 -type d -iname windows | head -n 1)
            if [[ -z $windows || -z $(find "$windows" -maxdepth 3 -type f -ipath '*/system32/config/system' | head -n 1) ]]; then
                umount /ntfs >/dev/null 2>&1
                continue
            fi
            setup=$(find "$windows" -maxdepth 1 -type d -iname setup | head -n 1)
            setup="${setup:-$windows/Setup}"
            target="$setup/NTLikeDrivers"
            scripts=$(find "$setup" -maxdepth 1 -type d -iname scripts 2>/dev/null | head -n 1)
            scripts="${scripts:-$setup/Scripts}"
            mkdir -p "$target" "$scripts"
            for name in "${folders[@]}"; do
                echo " * NTLike : pilotes $name"
                if [[ ! -d $source/$name ]]; then
                    echo "   dossier absent : $source/$name"
                elif cp -r "$source/$name" "$target/"; then
                    copied=1
                else
                    echo "   copie incomplete"
                    copied=1
                fi
            done
            if [[ $copied -eq 1 ]]; then
                printf '%s\r\n' \
                    '@echo off' \
                    'setlocal' \
                    'if not exist "%WINDIR%\Logs\NTLike" mkdir "%WINDIR%\Logs\NTLike"' \
                    'set "LOG=%WINDIR%\Logs\NTLike\Drivers.log"' \
                    'pnputil.exe /? | find /i "/add-driver" >nul' \
                    'if errorlevel 1 goto old' \
                    'pnputil.exe /add-driver "%~dp0*.inf" /subdirs /install >>"%LOG%" 2>&1' \
                    'goto done' \
                    ':old' \
                    'for /r "%~dp0." %%i in (*.inf) do pnputil.exe -i -a "%%i" >>"%LOG%" 2>&1' \
                    ':done' \
                    'reg.exe add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion" /v DevicePath /t REG_EXPAND_SZ /d "%%SystemRoot%%\inf" /f >nul' \
                    'exit /b 0' > "$target/install.cmd"
                line='@if exist "%WINDIR%\Setup\NTLikeDrivers\install.cmd" (call "%WINDIR%\Setup\NTLikeDrivers\install.cmd" & rd /s /q "%WINDIR%\Setup\NTLikeDrivers")'
                complete=$(find "$scripts" -maxdepth 1 -type f -iname setupcomplete.cmd | head -n 1)
                complete="${complete:-$scripts/SetupComplete.cmd}"
                if ! grep -qsF 'NTLikeDrivers\install.cmd' "$complete"; then
                    { printf '%s\r\n' "$line"; cat "$complete" 2>/dev/null; } > "$complete.new" && mv -f "$complete.new" "$complete"
                fi
            fi
            sync
            umount /ntfs >/dev/null 2>&1
            return 0
        done
    done
    echo " * NTLike : aucune partition Windows"
    return 0
}
ntlikeDrivers
unset -f ntlikeDrivers
