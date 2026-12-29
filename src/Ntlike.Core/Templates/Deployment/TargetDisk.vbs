Option Explicit
Dim RuleChoice, RuleNumber, RuleModels, RuleSerials, RuleMinGb, RuleMaxGb, RuleUsb, RuleUsed, RuleKeep, EfiSizeMb, HasRecovery
@@CONFIG@@

Const CodeChosen = 10
Const CodeConfirm = 11
Const CodeAsk = 12
Const CodeStop = 13

Dim Fso, Disks, Letters, WorkFolder, PartFile, SourceDrive, NeedGb, Asked, Divergent
Dim Outcome, Picked, Reason, KeepLines, KeepNote, KeepRecovery

Set Fso = CreateObject("Scripting.FileSystemObject")
Set Disks = CreateObject("Scripting.Dictionary")
Set Letters = CreateObject("Scripting.Dictionary")
WorkFolder = WScript.Arguments(0)
PartFile = WScript.Arguments(1)
SourceDrive = UCase(Left(WScript.Arguments(2), 2))
NeedGb = CDbl(WScript.Arguments(3))
Asked = -1
If WScript.Arguments.Count > 4 Then Asked = CLng(WScript.Arguments(4))
Divergent = False
Picked = -1
KeepLines = ""
KeepRecovery = False

ReadDisks
If Asked >= 0 Then
  DecideAsked
Else
  Decide
End If
If Picked >= 0 And RuleKeep Then CheckKeep
If Picked >= 0 Then CheckSectors
ShowDisks
Say Reason
WriteResult
WScript.Quit Outcome

'#inventory
Function Instances(space, className)
  Dim found, item, list
  Instances = Null
  Set list = CreateObject("Scripting.Dictionary")
  On Error Resume Next
  Set found = GetObject("winmgmts:\\.\" & space).InstancesOf(className)
  If found.Count = 0 Then
    If Err.Number = 0 Then Instances = Array()
    Exit Function
  End If
  If Err.Number <> 0 Then Exit Function
  On Error GoTo 0
  For Each item In found
    list.Add list.Count, item
  Next
  Instances = list.Items
End Function

Function RegistryValue(name)
  RegistryValue = ""
  On Error Resume Next
  RegistryValue = Text(CreateObject("WScript.Shell").RegRead(name))
End Function

Function FileFound(path)
  FileFound = Fso.FileExists(path)
End Function

Function DriveReady(letter)
  DriveReady = False
  On Error Resume Next
  DriveReady = Fso.GetDrive(letter).IsReady
End Function
'#end

' Lecture des disques, commune a deux scripts : elle declare ce qu'elle emploie, sauf Fso, Disks, Letters, SourceDrive, Divergent,
' WorkFolder et RuleUsb.
Dim Partitions, PartitionLetters

Class DiskPartition
  Public DiskNumber
  Public PartitionNumber
  Public DriveLetter
  Public GptType
  Public MbrType
  Public IsActive
  Public Size
  Public Offset
End Class

Function Text(value)
  If IsNull(value) Or IsEmpty(value) Then
    Text = ""
  ElseIf IsArray(value) Then
    Text = ""
  Else
    Text = Trim(CStr(value))
  End If
End Function

Function Value(text_)
  If IsNumeric(text_) Then
    Value = CDbl(text_)
  Else
    Value = 0
  End If
End Function

Sub Say(line)
  WScript.Echo Ascii(line)
End Sub

Function Ascii(line)
  Dim i, c
  Ascii = ""
  For i = 1 To Len(line)
    c = Mid(line, i, 1)
    If Asc(c) >= 32 And Asc(c) <= 126 Then
      Ascii = Ascii & c
    Else
      Ascii = Ascii & "?"
    End If
  Next
End Function

Function Normalized(value_)
  Normalized = UCase(Trim(value_))
  Do While Right(Normalized, 1) = "."
    Normalized = Left(Normalized, Len(Normalized) - 1)
  Loop
End Function

Function MatchesText(value_, pattern)
  Dim t, p, star, mark
  t = 1
  p = 1
  star = 0
  mark = 0
  MatchesText = False
  Do While t <= Len(value_)
    If Mid(pattern, p, 1) = "*" Then
      star = p
      mark = t
      p = p + 1
    ElseIf p <= Len(pattern) And (Mid(pattern, p, 1) = "?" Or Mid(pattern, p, 1) = Mid(value_, t, 1)) Then
      p = p + 1
      t = t + 1
    ElseIf star > 0 Then
      p = star + 1
      mark = mark + 1
      t = mark
    Else
      Exit Function
    End If
  Loop
  Do While Mid(pattern, p, 1) = "*"
    p = p + 1
  Loop
  MatchesText = (p > Len(pattern))
End Function

Function MatchesList(value_, patterns, contains)
  Dim i, pattern
  MatchesList = (UBound(patterns) < 0)
  For i = 0 To UBound(patterns)
    pattern = Normalized(patterns(i))
    If contains And InStr(pattern, "*") = 0 Then pattern = "*" & pattern & "*"
    If MatchesText(Normalized(value_), pattern) Then MatchesList = True
  Next
End Function

Function NewDisk(number)
  Dim d
  Set d = CreateObject("Scripting.Dictionary")
  d("number") = number
  d("model") = ""
  d("size") = 0
  d("bus") = ""
  d("removable") = False
  d("media") = ""
  d("serials") = ""
  d("source") = False
  d("partitions") = 0
  d("letters") = ""
  d("sector") = 512
  d("concern") = ""
  d("note") = ""
  d("ignored") = ""
  d("win32") = False
  d("storage") = False
  d("gpt") = False
  Set NewDisk = d
End Function

Function DiskOf(number)
  If Not Disks.Exists(number) Then Disks.Add number, NewDisk(number)
  Set DiskOf = Disks(number)
End Function

Sub AddSerial(d, value_)
  Dim t
  t = Normalized(Text(value_))
  If t <> "" And InStr(vbTab & d("serials") & vbTab, vbTab & t & vbTab) = 0 Then
    If d("serials") <> "" Then d("serials") = d("serials") & vbTab
    d("serials") = d("serials") & t
  End If
End Sub

Sub AddConcern(d, value_)
  If InStr(d("concern"), value_) = 0 Then
    If d("concern") <> "" Then d("concern") = d("concern") & ", "
    d("concern") = d("concern") & value_
  End If
End Sub

Function BusName(code)
  Select Case code
    Case 1 BusName = "SCSI"
    Case 2 BusName = "ATAPI"
    Case 3 BusName = "ATA"
    Case 4 BusName = "1394"
    Case 5 BusName = "SSA"
    Case 6 BusName = "Fibre"
    Case 7 BusName = "USB"
    Case 8 BusName = "RAID"
    Case 9 BusName = "iSCSI"
    Case 10 BusName = "SAS"
    Case 11 BusName = "SATA"
    Case 12 BusName = "SD"
    Case 13 BusName = "eMMC"
    Case 14 BusName = "virtuel"
    Case 15 BusName = "VHD"
    Case 16 BusName = "espace de stockage"
    Case 17 BusName = "NVMe"
    Case 18 BusName = "SCM"
    Case 19 BusName = "UFS"
    Case Else BusName = ""
  End Select
End Function

Sub ReadDisks
  Dim items, x, d, pnp, media, kind, t, parts, storage
  Set PartitionLetters = CreateObject("Scripting.Dictionary")
  items = Instances("root\cimv2", "Win32_DiskDrive")
  If IsNull(items) Then
    Say "Inventaire des disques impossible"
    WScript.Quit 1
  End If
  For Each x In items
    Set d = DiskOf(CLng(x.Index))
    d("win32") = True
    d("model") = Text(x.Model)
    d("size") = Value(Text(x.Size))
    AddSerial d, x.SerialNumber
    If Value(Text(x.BytesPerSector)) > 0 Then d("sector") = CLng(x.BytesPerSector)
    pnp = UCase(Text(x.PNPDeviceID))
    media = LCase(Text(x.MediaType))
    d("bus") = Text(x.InterfaceType)
    If d("bus") = "USB" Or Left(pnp, 3) = "USB" Then d("bus") = "USB"
    If InStr(pnp, "VEN_NVME") > 0 Then
      d("bus") = "NVMe"
      d("media") = "SSD"
    End If
    If Left(pnp, 3) = "SD\" Then d("bus") = "SD"
    d("removable") = (d("bus") = "USB" Or d("bus") = "1394" Or Left(media, 8) = "external" Or Left(media, 9) = "removable")
    If d("bus") = "SD" And Not d("removable") Then d("bus") = "eMMC"
  Next

  storage = Instances("root\Microsoft\Windows\Storage", "MSFT_Disk")
  If Not IsNull(storage) Then
    For Each x In storage
      Set d = DiskOf(CLng(x.Number))
      d("storage") = True
      If Not d("win32") Then
        d("model") = Text(x.FriendlyName)
        d("size") = Value(Text(x.Size))
      End If
      AddSerial d, x.SerialNumber
      If Value(Text(x.LogicalSectorSize)) > 0 Then d("sector") = CLng(x.LogicalSectorSize)
      If Value(Text(x.NumberOfPartitions)) > d("partitions") Then d("partitions") = CLng(x.NumberOfPartitions)
      d("gpt") = (Value(Text(x.PartitionStyle)) = 2)
      t = BusName(CLng(Value(Text(x.BusType))))
      If t = "" Then
        AddConcern d, "bus inconnu"
      Else
        d("bus") = t
        d("removable") = (t = "USB" Or t = "1394" Or t = "SD" Or t = "VHD")
        If t = "NVMe" Then d("media") = "SSD"
        If t = "espace de stockage" Then AddConcern d, "espace de stockage"
      End If
      If x.IsOffline Or x.IsReadOnly Then AddConcern d, "hors ligne ou en lecture seule"
      If Text(x.UniqueId) = "" Then AddConcern d, "sans identifiant"
    Next
    For Each x In Disks.Items
      If x("size") > 0 And Not x("removable") And x("win32") <> x("storage") Then Divergent = True
    Next
  End If

  items = Instances("root\Microsoft\Windows\Storage", "MSFT_PhysicalDisk")
  If Not IsNull(items) Then
    For Each x In items
      If IsNumeric(Text(x.DeviceId)) Then
        If Disks.Exists(CLng(x.DeviceId)) Then
          Set d = Disks(CLng(x.DeviceId))
          kind = Value(Text(x.MediaType))
          If kind = 3 Then d("media") = "HDD"
          If kind = 4 Then d("media") = "SSD"
          AddSerial d, x.SerialNumber
          AddSerial d, AdapterSerial(x)
        End If
      End If
    Next
  End If

  items = Instances("root\cimv2", "Win32_DiskPartition")
  If Not IsNull(items) Then
    Set parts = CreateObject("Scripting.Dictionary")
    For Each x In items
      parts(CLng(x.DiskIndex)) = parts(CLng(x.DiskIndex)) + 1
      If InStr(Text(x.Type), "Logical Disk Manager") > 0 And Disks.Exists(CLng(x.DiskIndex)) Then AddConcern Disks(CLng(x.DiskIndex)), "disque dynamique"
    Next
    For Each x In parts.Keys
      If Disks.Exists(x) Then
        Set d = Disks(x)
        If parts(x) > d("partitions") Then d("partitions") = parts(x)
      End If
    Next
  End If

  ReadLetters
  Partitions = Instances("root\Microsoft\Windows\Storage", "MSFT_Partition")
  If IsNull(Partitions) Then ReadPartitions
  For Each x In Partitions
    If Disks.Exists(CLng(x.DiskNumber)) Then ReadPartitionKind Disks(CLng(x.DiskNumber)), x
  Next
  ReadSource
End Sub

' Sans WinPE-StorageWMI, le type de chaque partition vient de diskpart, sa taille et sa lettre de WMI.
Sub ReadPartitions
  Dim all, known, number, d, found, x, w
  Set all = CreateObject("Scripting.Dictionary")
  known = Instances("root\cimv2", "Win32_DiskPartition")
  If IsNull(known) Then known = Array()
  For Each number In Disks.Keys
    Set d = Disks(number)
    If d("size") > 0 And (RuleUsb Or Not d("removable")) Then
      found = DiskpartPartitions(number)
      If UBound(found) + 1 > d("partitions") Then
        d("partitions") = UBound(found) + 1
      ElseIf UBound(found) < 0 And d("partitions") > 0 Then
        AddConcern d, "types de partitions illisibles"
      End If
      For Each x In found
        If x.GptType <> "" Then d("gpt") = True
        If x.GptType = "" And x.MbrType = "" Then AddConcern d, "types de partitions illisibles"
        For Each w In known
          If CLng(w.DiskIndex) = number And Text(w.StartingOffset) = x.Offset Then
            x.Size = Text(w.Size)
            x.IsActive = w.BootPartition
            If PartitionLetters.Exists(Text(w.DeviceID)) Then x.DriveLetter = PartitionLetters(Text(w.DeviceID))
          End If
        Next
        all.Add all.Count, x
      Next
    End If
  Next
  Partitions = all.Items
End Sub

' Les libelles suivent la langue de WinPE : seuls comptent les numeros, le type (GUID, ou deux chiffres hexadecimaux) et le decalage.
Function DiskpartPartitions(number)
  Dim list, line, commands, rows, x, index, value_
  Set list = CreateObject("Scripting.Dictionary")
  commands = "select disk " & number
  rows = False
  For Each line In Split(Diskpart(commands & vbCrLf & "list partition"), vbLf)
    line = Trim(Replace(line, vbCr, ""))
    If Left(line, 3) = "---" Then
      rows = True
    ElseIf line = "" Then
      rows = False
    ElseIf rows And First(line, "^\D*(\d+)\s") <> "" Then
      Set x = New DiskPartition
      x.DiskNumber = number
      x.PartitionNumber = CLng(First(line, "^\D*(\d+)\s"))
      x.GptType = ""
      x.MbrType = ""
      x.IsActive = False
      x.Offset = ""
      list.Add list.Count, x
      commands = commands & vbCrLf & "select partition " & x.PartitionNumber & vbCrLf & "detail partition"
    End If
  Next
  If list.Count > 0 Then
    index = -1
    For Each line In Split(Diskpart(commands), vbLf)
      line = Trim(Replace(line, vbCr, ""))
      value_ = First(line, "^[^:]*:\s*\{?([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?$")
      If value_ <> "" Then
        index = index + 1
        If index < list.Count Then list(index).GptType = "{" & LCase(value_) & "}"
      ElseIf First(line, "^[^:]*:\s*([0-9A-F]{2})$") <> "" Then
        index = index + 1
        If index < list.Count Then list(index).MbrType = CLng("&H" & First(line, "^[^:]*:\s*([0-9A-F]{2})$"))
      ElseIf index >= 0 And index < list.Count And First(line, "^[^:]*:\s*(\d+)$") <> "" Then
        list(index).Offset = First(line, "^[^:]*:\s*(\d+)$")
      End If
    Next
    If index + 1 <> list.Count Then
      For Each x In list.Items
        x.GptType = ""
        x.MbrType = ""
      Next
    End If
  End If
  DiskpartPartitions = list.Items
End Function

Function First(line, pattern)
  Dim expression, found
  First = ""
  Set expression = New RegExp
  expression.Pattern = pattern
  Set found = expression.Execute(line)
  If found.Count > 0 Then First = found(0).SubMatches(0)
End Function

Function Diskpart(commands)
  Dim path, file
  Diskpart = ""
  On Error Resume Next
  path = WorkFolder & "\read"
  Set file = Fso.CreateTextFile(path & ".txt", True)
  file.WriteLine commands
  file.Close
  CreateObject("WScript.Shell").Run "cmd.exe /c diskpart.exe /s """ & path & ".txt"" >""" & path & ".out""", 0, True
  Set file = Fso.OpenTextFile(path & ".out", 1)
  Diskpart = file.ReadAll
  file.Close
  Fso.DeleteFile path & ".txt"
  Fso.DeleteFile path & ".out"
End Function

Function AdapterSerial(x)
  AdapterSerial = ""
  On Error Resume Next
  AdapterSerial = x.AdapterSerialNumber
End Function

Sub ReadPartitionKind(d, x)
  Select Case LCase(Text(x.GptType))
    Case "{af9b60a0-1431-4f62-bc68-3311714a69ad}", "{5808c8aa-7e8f-42e0-85d2-e1e90434cfb3}" AddConcern d, "disque dynamique"
    Case "{e75caf8f-f680-4cee-afa3-b001e56efc2d}" AddConcern d, "membre d'un espace de stockage"
    Case "{a19d880f-05fc-4d3b-a006-743f0f84911e}", "{e6d6d379-f507-44c2-a23c-238f2a3df928}" AddConcern d, "membre d'un RAID ou d'un LVM"
  End Select
  Select Case CLng(Value(Text(x.MbrType)))
    Case 66 AddConcern d, "disque dynamique"
    Case 231 AddConcern d, "membre d'un espace de stockage"
    Case 142, 253 AddConcern d, "membre d'un RAID ou d'un LVM"
  End Select
End Sub

Sub ReadLetters
  Dim items, x, number, letter, d, locked
  items = Instances("root\cimv2", "Win32_LogicalDiskToPartition")
  If IsNull(items) Then Exit Sub
  For Each x In items
    number = Between(x.Antecedent, "Disk #", ",")
    letter = UCase(Left(Between(x.Dependent, "DeviceID=""", """"), 2))
    If IsNumeric(number) And Len(letter) = 2 Then
      Letters(letter) = CLng(number)
      PartitionLetters(Between(x.Antecedent, "DeviceID=""", """")) = letter
      If Disks.Exists(CLng(number)) Then
        Set d = Disks(CLng(number))
        d("letters") = Trim(d("letters") & " " & letter)
        If d("size") > 0 And Not DriveReady(letter) Then d("note") = d("note") & ", " & letter & " illisible (BitLocker ?)"
      End If
    End If
  Next
End Sub

Function Between(value_, first, last)
  Dim i, j
  Between = ""
  i = InStr(value_, first)
  If i = 0 Then Exit Function
  i = i + Len(first)
  j = InStr(i, value_, last)
  If j > 0 Then Between = Mid(value_, i, j - i)
End Function

Sub ReadSource
  Dim boot, letter
  MarkSource SourceDrive
  boot = RegistryValue("HKLM\SYSTEM\CurrentControlSet\Control\PEBootRamdiskSourceDrive")
  MarkSource UCase(Left(boot, 2))
  For Each letter In Letters.Keys
    If Disks.Exists(Letters(letter)) Then
      If Disks(Letters(letter))("removable") And FileFound(letter & "\sources\boot.wim") Then MarkSource letter
    End If
  Next
End Sub

Sub MarkSource(letter)
  Dim d
  If Not Letters.Exists(letter) Then Exit Sub
  If Not Disks.Exists(Letters(letter)) Then Exit Sub
  Set d = Disks(Letters(letter))
  d("source") = True
End Sub

Function Gigabytes(size)
  Gigabytes = Round(size / 1000000000)
End Function

Function WhyIgnored(d)
  Dim size, serial, found
  WhyIgnored = ""
  size = Gigabytes(d("size"))
  found = (UBound(RuleSerials) < 0)
  For Each serial In Split(d("serials"), vbTab)
    If MatchesList(serial, RuleSerials, False) Then found = True
  Next
  If d("source") Then
    WhyIgnored = "support d'installation"
  ElseIf d("size") = 0 Then
    WhyIgnored = "lecteur vide"
  ElseIf d("removable") And Not RuleUsb Then
    WhyIgnored = "USB ou amovible"
  ElseIf Not MatchesList(d("model"), RuleModels, True) Then
    WhyIgnored = "autre modele"
  ElseIf Not found Then
    WhyIgnored = "autre numero de serie"
  ElseIf (RuleMinGb > 0 And size < RuleMinGb) Or (RuleMaxGb > 0 And size > RuleMaxGb) Then
    WhyIgnored = "autre taille"
  ElseIf size < NeedGb Then
    WhyIgnored = "trop petit, " & NeedGb & " Go necessaires"
  End If
End Function

Sub Ask(why)
  Outcome = CodeAsk
  Reason = why
End Sub

Function SortedNumbers
  Dim keys, i, j, t
  keys = Disks.Keys
  For i = 0 To UBound(keys) - 1
    For j = i + 1 To UBound(keys)
      If keys(j) < keys(i) Then
        t = keys(i)
        keys(i) = keys(j)
        keys(j) = t
      End If
    Next
  Next
  SortedNumbers = keys
End Function

Sub Decide
  Dim number, d, kept, list, why, best, same, size
  kept = 0
  list = ""
  For Each number In SortedNumbers
    Set d = Disks(number)
    d("ignored") = WhyIgnored(d)
    If d("ignored") = "" Then
      kept = kept + 1
      If list <> "" Then list = list & ", "
      list = list & number
    End If
  Next
  If RuleChoice = "number" And Not Disks.Exists(CLng(RuleNumber)) Then
    Ask "Disque " & RuleNumber & " absent"
    Exit Sub
  End If
  If kept = 0 Then
    Ask "Aucun disque ne convient"
    Exit Sub
  End If
  If Divergent Then
    Ask "Inventaires de disques divergents"
    Exit Sub
  End If

  best = -1
  If kept = 1 Then
    best = CLng(list)
    why = "seul disque qui convient"
    If RuleChoice = "number" And best <> RuleNumber Then
      Ask "Le seul disque qui convient est le disque " & best & ", pas le disque " & RuleNumber
      Exit Sub
    End If
  ElseIf RuleChoice = "smallest" Or RuleChoice = "largest" Then
    same = ""
    For Each number In SortedNumbers
      Set d = Disks(number)
      If d("ignored") = "" Then
        size = Gigabytes(d("size"))
        If best < 0 Then
          best = number
          same = number
        ElseIf size = Gigabytes(Disks(best)("size")) Then
          same = same & ", " & number
        ElseIf (RuleChoice = "smallest") = (size < Gigabytes(Disks(best)("size"))) Then
          best = number
          same = number
        End If
      End If
    Next
    If InStr(same, ",") > 0 Then
      Ask "Disques de meme taille : " & same
      Exit Sub
    End If
    why = "le plus petit"
    If RuleChoice = "largest" Then why = "le plus grand"
  ElseIf RuleChoice = "nvme" Then
    For Each number In SortedNumbers
      Set d = Disks(number)
      If d("ignored") = "" And d("bus") = "NVMe" And why <> "premier NVMe" Then
        best = number
        why = "premier NVMe"
      ElseIf d("ignored") = "" And d("media") = "SSD" And best < 0 Then
        best = number
        why = "premier SSD"
      End If
    Next
    If best < 0 Then
      Ask "Ni NVMe ni SSD reconnu"
      Exit Sub
    End If
  Else
    Ask "Plusieurs disques conviennent : " & list
    Exit Sub
  End If

  Set d = Disks(best)
  Picked = best
  Outcome = CodeChosen
  Reason = "Disque " & best & " retenu : " & why
  If d("concern") <> "" Then
    Outcome = CodeConfirm
    Reason = Reason & ", " & d("concern")
  End If
  If d("partitions") > 0 And RuleUsed = "ask" Then
    Outcome = CodeConfirm
    Reason = Reason & ", deja employe"
  ElseIf d("partitions") > 0 And RuleUsed = "empty" Then
    Outcome = CodeStop
    Reason = Reason & ", mais il n'est pas vide"
  End If
End Sub

Sub DecideAsked
  Dim d
  If Not Disks.Exists(Asked) Then
    Ask "Disque " & Asked & " absent"
    Exit Sub
  End If
  Set d = Disks(Asked)
  If d("source") Then
    Ask "Disque " & Asked & " refuse : support d'installation"
    Exit Sub
  End If
  If d("size") = 0 Then
    Ask "Disque " & Asked & " refuse : lecteur vide"
    Exit Sub
  End If
  Picked = Asked
  Outcome = CodeConfirm
  Reason = "Disque " & Asked & " choisi au clavier"
  If Gigabytes(d("size")) < NeedGb Then Reason = Reason & ", trop petit, " & NeedGb & " Go necessaires"
  If d("concern") <> "" Then Reason = Reason & ", " & d("concern")
End Sub

Function IsUefi
  IsUefi = (RegistryValue("HKLM\SYSTEM\CurrentControlSet\Control\PEFirmwareType") = "2")
End Function

Sub CheckSectors
  If Disks(Picked)("sector") = 4096 And KeepLines = "" And IsUefi And EfiSizeMb < 260 Then
    Outcome = CodeStop
    Reason = Reason & ", mais un disque 4Kn demande une partition EFI de 260 Mo"
  End If
End Sub

Sub CheckKeep
  Dim d, why
  Set d = Disks(Picked)
  If d("partitions") = 0 Or Outcome = CodeStop Then Exit Sub
  why = PlanKeep(d)
  If why = "" Then
    Reason = Reason & ", partitions gardees : " & KeepNote
  Else
    KeepLines = ""
    KeepRecovery = False
    Outcome = CodeConfirm
    Reason = Reason & ". Partitions a garder non reconnues, " & why & " : TOUT le disque serait efface"
  End If
End Sub

Function PlanKeep(d)
  Dim x, letter, kind, mbr, uefi, system, windows, recovery, recoveries, systems, count, size
  KeepNote = ""
  uefi = IsUefi
  If d("concern") <> "" Then
    PlanKeep = d("concern")
    Exit Function
  End If
  If uefi <> d("gpt") Then
    PlanKeep = "disque et micrologiciel de types differents"
    Exit Function
  End If
  systems = 0
  recoveries = 0
  count = 0
  For Each x In Partitions
    If CLng(x.DiskNumber) = d("number") Then
      letter = LetterOf(x)
      kind = LCase(Text(x.GptType))
      mbr = CLng(Value(Text(x.MbrType)))
      If kind = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}" Or (Not uefi And x.IsActive) Then
        system = CLng(x.PartitionNumber)
        systems = systems + 1
        If letter <> "" And FileFound(letter & "\Windows\System32\config\SYSTEM") Then
          PlanKeep = "demarrage et Windows sur la meme partition"
          Exit Function
        End If
      ElseIf kind = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}" Then
      ElseIf kind = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}" Or mbr = 39 Then
        recovery = CLng(x.PartitionNumber)
        recoveries = recoveries + 1
      ElseIf letter <> "" And FileFound(letter & "\Windows\System32\config\SYSTEM") Then
        windows = CLng(x.PartitionNumber)
        size = Value(Text(x.Size))
        count = count + 1
      Else
        If letter = "S:" Or letter = "W:" Or letter = "R:" Then
          PlanKeep = "lettre " & letter & " occupee"
          Exit Function
        End If
        If letter <> "" And Not DriveReady(letter) Then
          PlanKeep = letter & " illisible (BitLocker ?)"
          Exit Function
        End If
        If KeepNote <> "" Then KeepNote = KeepNote & ", "
        KeepNote = KeepNote & Trim(CLng(x.PartitionNumber) & " " & letter)
      End If
    End If
  Next
  If count <> 1 Then
    PlanKeep = count & " partition de Windows"
    Exit Function
  End If
  If systems <> 1 Then
    PlanKeep = systems & " partition de demarrage"
    Exit Function
  End If
  If Gigabytes(size) < NeedGb Then
    PlanKeep = "partition de Windows trop petite, " & NeedGb & " Go necessaires"
    Exit Function
  End If
  If KeepNote = "" Then KeepNote = "aucune autre"
  KeepLines = "select disk " & d("number") & vbTab & "select partition " & system & vbTab & "assign letter=""S""" & vbTab _
    & "select partition " & windows & vbTab & "assign letter=""W"""
  If HasRecovery And recoveries = 1 Then
    KeepLines = KeepLines & vbTab & "select partition " & recovery & vbTab & "assign letter=""R""" & vbTab & "format quick fs=ntfs label=""Recovery"" override"
    KeepRecovery = True
  End If
  KeepLines = KeepLines & vbTab & "select partition " & windows & vbTab & "format quick fs=ntfs label=""Windows"" override" & vbTab & "list volume" & vbTab & "exit"
  PlanKeep = ""
End Function

Function LetterOf(x)
  Dim c
  LetterOf = ""
  c = x.DriveLetter
  If IsNull(c) Or IsEmpty(c) Then Exit Function
  If IsNumeric(c) Then
    If CLng(c) >= 65 And CLng(c) <= 90 Then LetterOf = Chr(CLng(c)) & ":"
  ElseIf Len(c) > 0 Then
    If Asc(c) >= 65 Then LetterOf = UCase(Left(c, 1)) & ":"
  End If
End Function

Sub ShowDisks
  Dim number, d, line
  For Each number In SortedNumbers
    Set d = Disks(number)
    line = "Disque " & number & " : " & d("model") & ", " & Gigabytes(d("size")) & " Go, " & d("bus")
    If d("media") <> "" Then line = line & ", " & d("media")
    If d("serials") <> "" Then line = line & ", serie " & Replace(d("serials"), vbTab, " / ")
    Select Case d("partitions")
      Case 0: line = line & ", aucune partition"
      Case 1: line = line & ", 1 partition"
      Case Else: line = line & ", " & d("partitions") & " partitions"
    End Select
    If d("letters") <> "" Then line = line & " " & d("letters")
    If d("sector") = 4096 Then line = line & ", 4Kn"
    line = line & d("note")
    If d("concern") <> "" Then line = line & ", " & d("concern")
    If d("ignored") <> "" Then line = line & " - ecarte : " & d("ignored")
    Say line
  Next
End Sub

Sub WriteResult
  Dim file, line, selected, source, letter
  Set file = Fso.CreateTextFile(WorkFolder & "\disk.txt", True)
  If Picked >= 0 And Outcome <> CodeStop Then
    file.WriteLine "DISK=" & Picked
    If KeepLines <> "" Then file.WriteLine "KEEP=1"
  End If
  file.Close
  If Picked < 0 Or Outcome = CodeStop Then Exit Sub

  Set file = Fso.CreateTextFile(WorkFolder & "\partition.txt", True)
  If KeepLines <> "" Then
    For Each line In Split(KeepLines, vbTab)
      file.WriteLine line
    Next
    file.Close
    Exit Sub
  End If
  For Each letter In Array("S:", "W:", "R:")
    If Letters.Exists(letter) Then
      file.WriteLine "select volume " & Left(letter, 1)
      file.WriteLine "remove letter=" & Left(letter, 1)
    End If
  Next
  file.WriteLine "select disk " & Picked
  selected = 0
  Set source = Fso.OpenTextFile(PartFile, 1)
  Do Until source.AtEndOfStream
    line = Trim(source.ReadLine)
    If LCase(Left(line, 3)) = "sel" And InStr(LCase(line), " dis") > 0 Then
      selected = selected + 1
    ElseIf line <> "" And LCase(Left(line, 3)) <> "rem" Then
      file.WriteLine line
    End If
  Loop
  source.Close
  file.Close
  If selected > 1 Then
    Fso.DeleteFile WorkFolder & "\partition.txt"
    Outcome = CodeStop
    Say "Script de partitionnement incoherent : plusieurs disques"
  End If
End Sub
