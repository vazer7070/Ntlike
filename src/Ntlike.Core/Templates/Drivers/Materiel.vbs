Option Explicit
Dim Fso, Disks, Letters, SourceDrive, Divergent, WorkFolder, RuleUsb, Folder, Json, FileName, Address, Serial, Stream

Set Fso = CreateObject("Scripting.FileSystemObject")
Set Disks = CreateObject("Scripting.Dictionary")
Set Letters = CreateObject("Scripting.Dictionary")
Folder = WScript.Arguments(0)
SourceDrive = UCase(Left(WScript.Arguments(1), 2))
Divergent = False
WorkFolder = Fso.GetSpecialFolder(2).Path
RuleUsb = True

ReadDisks
Address = NetworkAddress()
Serial = FirstOf("Win32_BIOS", "SerialNumber")
Json = Computer()
FileName = FileNameOf(RegistryValue(Bios & "SystemProductName"), Address, Serial)
Set Stream = Fso.CreateTextFile(Folder & "\" & FileName, True, True)
Stream.Write Json
Stream.Close
Say "Materiel releve : " & FileName
WScript.Quit 0

Function Bios
  Bios = "HKLM\HARDWARE\DESCRIPTION\System\BIOS\"
End Function

Function Read(item, name)
  Read = Null
  On Error Resume Next
  Read = item.Properties_(name).Value
End Function

Function FirstOf(className, name)
  Dim items
  FirstOf = ""
  items = Instances("root\cimv2", className)
  If IsNull(items) Then Exit Function
  If UBound(items) < 0 Then Exit Function
  FirstOf = Text(Read(items(0), name))
End Function

Function Pick(a, b)
  Pick = Trim(a)
  If Pick = "" Then Pick = Trim(b)
End Function

Function NetworkAddress
  Dim items, x, t
  NetworkAddress = ""
  items = Instances("root\cimv2", "Win32_NetworkAdapterConfiguration")
  If IsNull(items) Then Exit Function
  For Each x In items
    If Read(x, "IPEnabled") = True And NetworkAddress = "" Then
      t = Replace(Text(Read(x, "MACAddress")), ":", "")
      If Len(t) = 12 Then NetworkAddress = t
    End If
  Next
End Function

Function FileNameOf(model, mac, number)
  Dim value_, i, c
  value_ = Pick(model, "Modele") & "_" & Pick(mac, number)
  FileNameOf = ""
  For i = 1 To Len(value_)
    c = Mid(value_, i, 1)
    If InStr("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.", c) = 0 Then c = "-"
    FileNameOf = FileNameOf & c
  Next
  FileNameOf = Left(FileNameOf, 100) & "@@EXTENSION@@"
End Function

Function Quoted(value_)
  Dim i
  Quoted = Replace(Replace(value_, "\", "\\"), """", "\""")
  For i = 0 To 31
    Quoted = Replace(Quoted, Chr(i), " ")
  Next
  Quoted = """" & Quoted & """"
End Function

Function Field(name, value_)
  Field = ""
  If Text(value_) <> "" Then Field = """" & name & """:" & Quoted(Text(value_)) & ","
End Function

Function ArrayOf(values)
  Dim v
  ArrayOf = ""
  If IsArray(values) Then
    For Each v In values
      If Text(v) <> "" Then
        If ArrayOf <> "" Then ArrayOf = ArrayOf & ","
        ArrayOf = ArrayOf & Quoted(Text(v))
      End If
    Next
  End If
  ArrayOf = "[" & ArrayOf & "]"
End Function

Function DeviceJson(x)
  Dim id, driver, root, problem
  id = Text(Read(x, "PNPDeviceID"))
  problem = Value(Text(Read(x, "ConfigManagerErrorCode")))
  DeviceJson = "{" & Field("name", Read(x, "Name")) & Field("class", Read(x, "PNPClass")) & Field("classGuid", Read(x, "ClassGuid")) _
    & Field("manufacturer", Read(x, "Manufacturer")) & Field("instanceId", id) & Field("status", Read(x, "Status"))
  driver = RegistryValue("HKLM\SYSTEM\CurrentControlSet\Enum\" & id & "\Driver")
  If driver <> "" Then
    root = "HKLM\SYSTEM\CurrentControlSet\Control\Class\" & driver & "\"
    DeviceJson = DeviceJson & Field("driverInf", RegistryValue(root & "InfPath")) & Field("driverProvider", RegistryValue(root & "ProviderName")) _
      & Field("driverVersion", RegistryValue(root & "DriverVersion"))
  End If
  DeviceJson = DeviceJson & """problem"":" & CStr(problem) & ",""hardwareIds"":" & ArrayOf(Read(x, "HardwareID")) _
    & ",""compatibleIds"":" & ArrayOf(Read(x, "CompatibleID")) & "}"
End Function

Function DiskJson(d)
  Dim media, removable
  media = "unknown"
  If d("media") = "SSD" Then media = "ssd"
  If d("media") = "HDD" Then media = "hardDisk"
  removable = "false"
  If d("removable") Then removable = "true"
  DiskJson = "{""number"":" & CStr(d("number")) & "," & Field("model", d("model")) & Field("bus", d("bus")) & """media"":""" & media & """,""sizeBytes"":" & CStr(d("size")) _
    & ",""isRemovable"":" & removable & ",""partitionCount"":" & CStr(d("partitions")) & ",""serialNumbers"":" & ArrayOf(Split(d("serials"), vbTab)) & "}"
End Function

Function Computer
  Dim items, x, parts
  Computer = "{""format"":""@@FORMAT@@"",""version"":@@VERSION@@,""computers"":[{" & vbCrLf _
    & Field("name", Address) _
    & Field("manufacturer", Pick(RegistryValue(Bios & "SystemManufacturer"), FirstOf("Win32_ComputerSystem", "Manufacturer"))) _
    & Field("model", Pick(RegistryValue(Bios & "SystemProductName"), FirstOf("Win32_ComputerSystem", "Model"))) _
    & Field("version", RegistryValue(Bios & "SystemVersion")) & Field("sku", RegistryValue(Bios & "SystemSKU")) _
    & Field("board", RegistryValue(Bios & "BaseBoardProduct")) & Field("serialNumber", Serial)
  Select Case UCase(RegistryValue("HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment\PROCESSOR_ARCHITECTURE"))
    Case "AMD64" Computer = Computer & """architecture"":""amd64"","
    Case "ARM64" Computer = Computer & """architecture"":""arm64"","
    Case "X86" Computer = Computer & """architecture"":""x86"","
  End Select
  Computer = Computer & """origin"":""winPE"",""devices"":[" & vbCrLf

  items = Instances("root\cimv2", "Win32_PnPEntity")
  parts = ""
  If Not IsNull(items) Then
    For Each x In items
      If parts <> "" Then parts = parts & "," & vbCrLf
      parts = parts & DeviceJson(x)
    Next
  End If
  Computer = Computer & parts & "]," & vbCrLf & """disks"":["
  parts = ""
  For Each x In Disks.Items
    If parts <> "" Then parts = parts & "," & vbCrLf
    parts = parts & DiskJson(x)
  Next
  Computer = Computer & parts & "]}]}" & vbCrLf
End Function

@@DISKS@@
