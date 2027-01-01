// Compilé par PowerShell 7 (Add-Type), hors du projet : voir TestSupport/WindowsPowerShellJson.cs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Management.Automation;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Ntlike.WindowsPowerShellJson
{
    /// <summary>
    /// ConvertTo-Json tel que Windows PowerShell 5.1 l'exécute : le résultat d'une commande muette s'écrit {} et non null, un tableau rendu par une commande
    /// s'écrit {"value":[…],"Count":n}, une ligne de Get-Content emporte ses propriétés, une date s'écrit "\/Date(n)\/", une clé doit être un texte.
    /// </summary>
    [Cmdlet(VerbsData.ConvertTo, "Json")]
    public sealed class ConvertToJson : PSCmdlet
    {
        private readonly List<object> _items = new();

        [Parameter(Position = 0, Mandatory = true, ValueFromPipeline = true)]
        [AllowNull]
        public object InputObject { get; set; }

        [Parameter]
        [ValidateRange(1, 100)]
        public int Depth { get; set; } = 2;

        [Parameter]
        public SwitchParameter Compress { get; set; }

        protected override void ProcessRecord()
        {
            if (InputObject != null)
            {
                _items.Add(InputObject);
            }
        }

        protected override void EndProcessing()
        {
            if (_items.Count > 0)
            {
                var text = new StringBuilder();
                Write(text, Process(_items.Count > 1 ? _items.ToArray() : _items[0], 0), 0);
                WriteObject(text.ToString());
            }
        }

        private object Process(object value, int depth)
        {
            var wrapper = value as PSObject;
            var item = wrapper == null ? value : wrapper.BaseObject;
            object result;
            var isText = false;
            if (item == null || item is DBNull || item is string || item is DateTime || item is DateTimeOffset || item is Guid || item is Uri || item is decimal || item.GetType().IsPrimitive)
            {
                result = item;
            }
            else if (item is Enum)
            {
                var type = Enum.GetUnderlyingType(item.GetType());
                result = type == typeof(long) || type == typeof(ulong) ? item.ToString() : item;
            }
            else if (depth > Depth)
            {
                isText = wrapper != null && wrapper.ImmediateBaseObject is PSCustomObject;
                result = LanguagePrimitives.ConvertTo(isText ? wrapper : item, typeof(string), CultureInfo.InvariantCulture);
            }
            else if (item is IDictionary table)
            {
                result = Table(table, depth);
            }
            else if (item is IEnumerable list)
            {
                var values = new List<object>();
                foreach (var entry in list)
                {
                    values.Add(Process(entry, depth + 1));
                }

                result = values;
            }
            else
            {
                result = Custom(item, depth);
            }

            return wrapper == null || isText ? result : Extended(wrapper, item, result, depth);
        }

        private Dictionary<string, object> Table(IDictionary table, int depth)
        {
            var result = new Dictionary<string, object>();
            foreach (DictionaryEntry entry in table)
            {
                if (entry.Key is not string name)
                {
                    ThrowTerminatingError(new ErrorRecord(
                        new InvalidOperationException("The type '" + table.GetType().FullName + "' is not supported for serialization or deserialization of a dictionary. Keys must be strings."),
                        "NonStringKeyInDictionary", ErrorCategory.InvalidOperation, table));
                    return result;
                }

                result.Add(name, Process(entry.Value, depth + 1));
            }

            return result;
        }

        private Dictionary<string, object> Custom(object item, int depth)
        {
            var result = new Dictionary<string, object>();
            foreach (var field in item.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                result[field.Name] = Process(field.GetValue(item), depth + 1);
            }

            foreach (var property in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetGetMethod() is { } get && get.GetParameters().Length == 0)
                {
                    object value = null;
                    try
                    {
                        value = get.Invoke(item, null);
                    }
                    catch (TargetInvocationException)
                    {
                    }

                    result[property.Name] = Process(value, depth + 1);
                }
            }

            return result;
        }

        /// <summary>Propriétés ajoutées à l'objet par PowerShell. Windows PowerShell 5.1 donne aussi « Count » à tout tableau.</summary>
        private object Extended(PSObject wrapper, object item, object result, int depth)
        {
            var wasTable = result is Dictionary<string, object>;
            var table = result as Dictionary<string, object> ?? new Dictionary<string, object> { ["value"] = result };
            var isObject = item is not IEnumerable && wasTable;
            foreach (var property in wrapper.Properties)
            {
                var isExtended = (property.MemberType & (PSMemberTypes.NoteProperty | PSMemberTypes.AliasProperty | PSMemberTypes.ScriptProperty | PSMemberTypes.CodeProperty)) != 0;
                if ((isExtended || isObject) && !table.ContainsKey(property.Name))
                {
                    object value = null;
                    try
                    {
                        value = property.Value;
                    }
                    catch (RuntimeException)
                    {
                    }

                    table[property.Name] = Process(value, depth + 1);
                }
            }

            if (item is Array array && !table.ContainsKey("Count"))
            {
                table["Count"] = array.Length;
            }

            return !wasTable && table.Count == 1 ? result : table;
        }

        private void Write(StringBuilder text, object value, int level)
        {
            switch (value)
            {
                case null:
                case DBNull:
                    text.Append("null");
                    break;
                case bool flag:
                    text.Append(flag ? "true" : "false");
                    break;
                case DateTime date:
                    text.Append("\"\\/Date(").Append((date.ToUniversalTime() - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond).Append(")\\/\"");
                    break;
                case DateTimeOffset date:
                    text.Append("\"\\/Date(").Append(date.ToUnixTimeMilliseconds()).Append(")\\/\"");
                    break;
                case Enum number:
                    text.Append(number.ToString("D"));
                    break;
                case double or float:
                    text.Append(((IFormattable)value).ToString("R", CultureInfo.InvariantCulture));
                    break;
                case Dictionary<string, object> table:
                    var names = new List<string>(table.Keys);
                    Block(text, '{', '}', names.Count, level, i =>
                    {
                        Quote(text, names[i]);
                        text.Append(Compress ? ":" : ": ");
                        Write(text, table[names[i]], level + 1);
                    });
                    break;
                case List<object> list:
                    Block(text, '[', ']', list.Count, level, i => Write(text, list[i], level + 1));
                    break;
                case string or char or Guid or Uri:
                    Quote(text, value.ToString());
                    break;
                default:
                    text.Append(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                    break;
            }
        }

        private void Block(StringBuilder text, char open, char close, int count, int level, Action<int> write)
        {
            text.Append(open);
            for (var i = 0; i < count; i++)
            {
                text.Append(i == 0 ? "" : ",");
                Line(text, level + 1);
                write(i);
            }

            if (count > 0)
            {
                Line(text, level);
            }

            text.Append(close);
        }

        private void Line(StringBuilder text, int level)
        {
            if (!Compress)
            {
                text.Append(Environment.NewLine).Append(' ', level * 2);
            }
        }

        private static void Quote(StringBuilder text, string value)
        {
            text.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\f': text.Append("\\f"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < ' ' || c is '<' or '>' or '&' or '\'' or '\u0085' or '\u2028' or '\u2029')
                        {
                            text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            text.Append(c);
                        }

                        break;
                }
            }

            text.Append('"');
        }
    }

    /// <summary>
    /// ConvertFrom-Json tel que Windows PowerShell 5.1 l'exécute : un tableau sort d'un bloc, une date ISO reste un texte, un entier est un Int32 quand il y tient,
    /// un nombre à virgule un Decimal, et un commentaire est refusé.
    /// </summary>
    [Cmdlet(VerbsData.ConvertFrom, "Json")]
    public sealed class ConvertFromJson : PSCmdlet
    {
        private readonly List<string> _lines = new();

        [Parameter(Position = 0, Mandatory = true, ValueFromPipeline = true)]
        [AllowEmptyString]
        public string InputObject { get; set; }

        protected override void ProcessRecord() => _lines.Add(InputObject);

        protected override void EndProcessing()
        {
            if (_lines.Count > 1)
            {
                // Chaque ligne est un document, ou toutes n'en font qu'un.
                try
                {
                    Convert(_lines[0]);
                    for (var i = 1; i < _lines.Count; i++)
                    {
                        Convert(_lines[i]);
                    }

                    return;
                }
                catch (JsonException)
                {
                }
            }

            try
            {
                Convert(string.Join(Environment.NewLine, _lines));
            }
            catch (JsonException ex)
            {
                ThrowTerminatingError(new ErrorRecord(new ArgumentException("Invalid JSON primitive: " + ex.Message), "System.ArgumentException", ErrorCategory.NotSpecified, null));
            }
        }

        private void Convert(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                WriteObject(null);
                return;
            }

            using var document = JsonDocument.Parse(text);
            WriteObject(Read(document.RootElement));
        }

        private object Read(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var result = new PSObject();
                    foreach (var property in element.EnumerateObject())
                    {
                        if (result.Properties[property.Name] is { } same)
                        {
                            var message = "Cannot convert the JSON string because a dictionary that was converted from the string contains the duplicated keys '" + same.Name + "' and '" + property.Name + "'.";
                            ThrowTerminatingError(new ErrorRecord(new InvalidOperationException(message), "DuplicateKeysInJsonString", ErrorCategory.InvalidOperation, null));
                        }

                        result.Properties.Add(new PSNoteProperty(property.Name, Read(property.Value)));
                    }

                    return result;
                case JsonValueKind.Array:
                    var list = new List<object>();
                    foreach (var item in element.EnumerateArray())
                    {
                        list.Add(Read(item));
                    }

                    return list.ToArray();
                case JsonValueKind.String:
                    var raw = element.GetRawText();
                    return raw.StartsWith("\"\\/Date(", StringComparison.Ordinal) && raw.EndsWith(")\\/\"", StringComparison.Ordinal) && long.TryParse(raw.AsSpan(8, raw.Length - 12), out var ticks)
                        ? DateTime.UnixEpoch.AddMilliseconds(ticks)
                        : element.GetString();
                case JsonValueKind.Number:
                    var number = element.GetRawText();
                    return int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var small) ? small
                        : long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var large) ? large
                        : decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out var exact) ? exact
                        : double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                default:
                    return null;
            }
        }
    }
}
