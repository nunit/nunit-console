// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Xml;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Reads the name of the root element of a test event, and its id attribute.
    /// </summary>
    internal static class TestEventHeader
    {
        /// <summary>
        /// Reads the name and the id from the start tag of the event. An event the scan does not
        /// understand, for instance one with an XML declaration or with an entity in the id, is
        /// read by an <see cref="XmlReader"/> instead.
        /// </summary>
        public static void Read(string report, out string name, out string id)
        {
            if (!TryScan(report, out name, out id))
                ReadWithXmlReader(report, out name, out id);
        }

        // The scan does not validate the event. It stops at the id, so malformed text after that
        // is accepted.
        private static bool TryScan(string report, out string name, out string id)
        {
            name = null;
            id = null;

            int pos = SkipWhiteSpace(report, 0);
            if (pos >= report.Length || report[pos] != '<')
                return false;

            int start = ++pos;
            pos = SkipName(report, pos);
            if (pos == start)
                return false;
            name = report.Substring(start, pos - start);

            while (true)
            {
                pos = SkipWhiteSpace(report, pos);
                if (pos >= report.Length)
                    return false;
                if (report[pos] == '>' || report[pos] == '/')
                    return true; // the end of the tag: there is no id

                start = pos;
                pos = SkipName(report, pos);
                int length = pos - start;
                if (length == 0)
                    return false;

                pos = SkipWhiteSpace(report, pos);
                if (pos >= report.Length || report[pos] != '=')
                    return false;
                pos = SkipWhiteSpace(report, pos + 1);
                if (pos >= report.Length || (report[pos] != '"' && report[pos] != '\''))
                    return false;

                int valueStart = pos + 1;
                int valueEnd = report.IndexOf(report[pos], valueStart);
                if (valueEnd < 0)
                    return false;

                if (length == 2 && report[start] == 'i' && report[start + 1] == 'd')
                {
                    id = report.Substring(valueStart, valueEnd - valueStart);
                    return id.IndexOf('&') < 0;
                }

                pos = valueEnd + 1;
            }
        }

        private static int SkipWhiteSpace(string text, int pos)
        {
            while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t' || text[pos] == '\r' || text[pos] == '\n'))
                pos++;
            return pos;
        }

        private static int SkipName(string text, int pos)
        {
            while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '-' || text[pos] == '_' || text[pos] == ':' || text[pos] == '.'))
                pos++;
            return pos;
        }

        private static void ReadWithXmlReader(string report, out string name, out string id)
        {
            using (var stringReader = new StringReader(report))
            using (var reader = XmlReader.Create(stringReader))
            {
                // go to starting point
                reader.MoveToContent();

                if (reader.NodeType != XmlNodeType.Element)
                    throw new InvalidOperationException("Expected to find root element");

                name = reader.Name;
                id = reader.GetAttribute("id");
            }
        }
    }
}
