namespace Ntlike.Core.Linux.Identity;

/// <summary>Claviers et variantes que les installeurs d'Ubuntu connaissent tous (listes de 20.04, 24.04 et 26.04).</summary>
public static class LinuxKeyboardNames
{
    /// <summary>Variantes de chaque clavier (<c>fr:azerty,bepo</c>).</summary>
    private static readonly Dictionary<string, HashSet<string>> Known = (
        "af:fa-olpc,ps,uz,uz-olpc al:plisi,veqilharxhi am:eastern,eastern-alt,phonetic,phonetic-alt,western ara:azerty,azerty_digits,buckwalter,digits,mac,olpc "
        + "at:mac,nodeadkeys au az:cyrillic ba:alternatequotes,unicode,unicodeus,us bd:probhat be:iso-alternate,nodeadkeys,oss,oss_latin9,wang "
        + "bg:bas_phonetic,phonetic br:dvorak,nativo,nativo-epo,nativo-us,nodeadkeys,thinkpad brai:left_hand,left_hand_invert,right_hand,right_hand_invert bt bw "
        + "by:latin,legacy ca:eng,fr-dvorak,fr-legacy,ike,multix cd ch:de_mac,de_nodeadkeys,fr,fr_mac,fr_nodeadkeys,legacy cm:azerty,dvorak,french,mmuock,qwerty "
        + "cn:altgr-pinyin,mon_manchu_galik,mon_todo_galik,mon_trad,mon_trad_galik,mon_trad_manchu,mon_trad_todo,mon_trad_xibe,tib,tib_asciinum,ug "
        + "cz:bksl,dvorak-ucw,qwerty,qwerty-mac,qwerty_bksl,rus,ucw "
        + "de:T3,deadacute,deadgraveacute,deadtilde,dsb,dsb_qwertz,dvorak,mac,mac_nodeadkeys,neo,nodeadkeys,qwerty,ro,ro_nodeadkeys,ru,tr "
        + "dk:dvorak,mac,mac_nodeadkeys,nodeadkeys,winkeys dz:ar,ber ee:dvorak,nodeadkeys,us epo:legacy es:ast,cat,deadtilde,dvorak,nodeadkeys,winkeys et "
        + "fi:classic,mac,nodeadkeys,smi,winkeys fo:nodeadkeys "
        + "fr:afnor,azerty,bepo,bepo_afnor,bepo_latin9,bre,dvorak,geo,latin9,latin9_nodeadkeys,mac,nodeadkeys,oci,oss,oss_latin9,oss_nodeadkeys,us "
        + "gb:colemak,dvorak,dvorakukp,extd,intl,mac,mac_intl,pl ge:ergonomic,mess,os,ru gh:akan,avn,ewe,fula,ga,generic,gillbt,hausa gn "
        + "gr:nodeadkeys,polytonic,simple hr:alternatequotes,unicode,unicodeus,us "
        + "hu:101_qwerty_comma_dead,101_qwerty_comma_nodead,101_qwerty_dot_dead,101_qwerty_dot_nodead,101_qwertz_comma_dead,101_qwertz_comma_nodead,101_qwertz_dot_dead,"
        + "101_qwertz_dot_nodead,102_qwerty_comma_dead,102_qwerty_comma_nodead,102_qwerty_dot_dead,102_qwerty_dot_nodead,102_qwertz_comma_dead,102_qwertz_comma_nodead,"
        + "102_qwertz_dot_dead,102_qwertz_dot_nodead,nodeadkeys,qwerty,standard id ie:CloGaelach,UnicodeExpert,ogam,ogam_is434 il:biblical,lyx,phonetic "
        + "in:ben,ben_baishakhi,ben_bornona,ben_gitanjali,ben_inscript,ben_probhat,bolnagri,eng,guj,guru,hin-kagapa,hin-wx,jhelum,kan,kan-kagapa,mal,mal_enhanced,"
        + "mal_lalitha,mar-kagapa,ori,san-kagapa,tam,tel,tel-kagapa,tel-sarala,urd-phonetic,urd-phonetic3,urd-winkeys iq:ku,ku_alt,ku_ara,ku_f "
        + "ir:ku,ku_alt,ku_ara,ku_f,pes_keypad is:dvorak,mac,mac_legacy it:fur,geo,ibm,mac,nodeadkeys,scn,us,winkeys jp:OADG109A,dvorak,kana,kana86,mac ke:kik "
        + "kg:phonetic kh kr:kr104 kz:ext,kazrus,latin,ruskaz la:stea latam:colemak,deadtilde,dvorak,nodeadkeys lk:tam_TAB,tam_unicode,us "
        + "lt:ibm,lekp,lekpa,sgs,std,us lv:adapted,apostrophe,ergonomic,fkey,modern,tilde "
        + "ma:french,tifinagh,tifinagh-alt,tifinagh-alt-phonetic,tifinagh-extended,tifinagh-extended-phonetic,tifinagh-phonetic md:gag "
        + "me:cyrillic,cyrillicalternatequotes,cyrillicyz,latinalternatequotes,latinunicode,latinunicodeyz,latinyz mk:nodeadkeys ml:fr-oss,us-intl,us-mac "
        + "mm:zawgyi mn mt:alt-gb,alt-us,us mv my:phonetic ng:hausa,igbo,yoruba nl:mac,std "
        + "no:colemak,dvorak,mac,mac_nodeadkeys,nodeadkeys,smi,smi_nodeadkeys,winkeys np "
        + "ph:capewell-dvorak,capewell-dvorak-bay,capewell-qwerf2k6,capewell-qwerf2k6-bay,colemak,colemak-bay,dvorak,dvorak-bay,qwerty-bay "
        + "pk:ara,snd,urd-crulp,urd-nla pl:csb,dvorak,dvorak_altquotes,dvorak_quotes,dvp,legacy,qwertz,ru_phonetic_dvorak,szl "
        + "pt:mac,mac_nodeadkeys,nativo,nativo-epo,nativo-us,nodeadkeys ro:std,winkeys "
        + "rs:alternatequotes,latin,latinalternatequotes,latinunicode,latinunicodeyz,latinyz,rue,yz "
        + "ru:bak,chm,cv,cv_latin,dos,kom,legacy,mac,os_legacy,os_winkeys,phonetic,phonetic_azerty,phonetic_dvorak,phonetic_winkeys,sah,srp,tt,typewriter,"
        + "typewriter-legacy,udm,xal se:dvorak,mac,nodeadkeys,rus,smi,svdvorak,swl,us,us_dvorak si:alternatequotes,us sk:bksl,qwerty,qwerty_bksl sn "
        + "sy:ku,ku_alt,ku_f,syc,syc_phonetic tg th:pat,tis tj:legacy tm:alt tr:alt,f,intl,ku,ku_alt,ku_f tw:indigenous,saisiyat tz "
        + "ua:homophonic,legacy,phonetic,typewriter,winkeys "
        + "us:alt-intl,altgr-intl,chr,colemak,dvorak,dvorak-alt-intl,dvorak-classic,dvorak-intl,dvorak-l,dvorak-r,dvp,euro,hbs,intl,mac,norman,olpc2,rus,workman,workman-intl "
        + "uz:latin vn:fr,us za")
        .Split(' ').Select(k => k.Split(':')).ToDictionary(k => k[0], k => k.Skip(1).SelectMany(v => v.Split(',')).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

    public static bool HasLayout(string layout) => Known.ContainsKey(layout);

    /// <summary>Une variante vide convient à tout clavier connu.</summary>
    public static bool HasVariant(string layout, string variant) => Known.TryGetValue(layout, out var variants) && (variant.Length == 0 || variants.Contains(variant));

    /// <summary>
    /// Claviers et variantes que l'installeur accepte : autant de variantes que de claviers, sans celles qu'il ne connaît pas ; null si aucun clavier n'est connu.
    /// </summary>
    public static (string Layout, string Variant)? ForInstaller(string layout, string? variant)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var variants = (variant ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
        var known = layout.Split(',', StringSplitOptions.TrimEntries)
            .Select((l, i) => (Layout: l, Variant: variants.ElementAtOrDefault(i) is { } v && HasVariant(l, v) ? v : string.Empty)).Where(k => HasLayout(k.Layout)).ToList();
        return known.Count == 0 ? null : (string.Join(',', known.Select(k => k.Layout)), string.Join(',', known.Select(k => k.Variant)));
    }
}
