// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml;
using NUnit.Engine.Internal;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Test Frameworks, don't always handle cancellation. Those that do may
    /// not always handle it correctly. In fact, even NUnit itself, through 
    /// at least release 3.12, fails to cancel a test that's in an infinite
    /// loop. In addition, it's possible for user code to defeat cancellation,
    /// even forced cancellation or kill.
    /// 
    /// The engine needs to protect itself from such problems by assuring that
    /// any test for which cancellation is requested is fully cancelled, with
    /// nothing left behind. Further, it needs to generate notifications to
    /// tell the runner what happened.
    /// 
    /// WorkItemTracker examines test events and keeps track of those tests
    /// that have started but not yet finished. It implements ITestEventListener
    /// in order to capture events. It allows waiting for all items to complete.
    /// Once the test has been cancelled, it provide notifications to the runner
    /// so the information may be displayed.
    /// </summary>
    internal sealed class WorkItemTracker : ITestEventListener
    {
        /// <summary>
        /// Holds data about recorded test that started.
        /// </summary>
        private sealed class InProgressItem : IComparable<InProgressItem>
        {
            private readonly int _order;

            public InProgressItem(int order, string id, string name, string report)
            {
                _order = order;
                Id = id;
                Name = name;
                Report = report;
            }

            public string Id { get; }

            public string Name { get; }

            /// <summary>
            /// The start event itself. Its attributes are only needed when the item
            /// never completes, so they are not read before that.
            /// </summary>
            public string Report { get; }

            public Dictionary<string, string> ReadProperties()
            {
                using (var stringReader = new StringReader(Report))
                using (var reader = XmlReader.Create(stringReader))
                {
                    reader.MoveToContent();

                    var properties = new Dictionary<string, string>(reader.AttributeCount);
                    while (reader.MoveToNextAttribute())
                        properties.Add(reader.Name, reader.Value);

                    return properties;
                }
            }

            public int CompareTo(InProgressItem other)
            {
                // for signaling purposes, return in reverse order
                return _order.CompareTo(other._order) * -1;
            }
        }

        private static readonly Logger log = InternalTrace.GetLogger(typeof(WorkItemTracker));

        // items are keyed by id
        private readonly Dictionary<string, InProgressItem> _itemsInProcess = new Dictionary<string, InProgressItem>();
        private readonly ManualResetEvent _allItemsComplete = new ManualResetEvent(false);
        private readonly object _trackerLock = new object();

        // incrementing ordering id for work items so we can traverse in correct order
        private int _itemOrderNumberCounter = 1;

        // when sending thousands of cancelled notifications, it makes sense to reuse string builder, used inside a lock
        private readonly StringBuilder _notificationBuilder = new StringBuilder();

        // we want to write just the main element without XML declarations
        private static readonly XmlWriterSettings XmlWriterSettings = new XmlWriterSettings { ConformanceLevel = ConformanceLevel.Fragment };

        public void Clear()
        {
            lock (_trackerLock)
            {
                _itemsInProcess.Clear();
                _allItemsComplete.Reset();
                _itemOrderNumberCounter = 1;
            }
        }

        public bool WaitForCompletion(int millisecondsTimeout)
        {
            return _allItemsComplete.WaitOne(millisecondsTimeout);
        }

        public void SendPendingTestCompletionEvents(ITestEventListener listener)
        {
            lock (_trackerLock)
            {
                // Signal completion of all pending suites, in reverse order
                var toNotify = new List<InProgressItem>(_itemsInProcess.Values);
                toNotify.Sort();

                foreach (var item in toNotify)
                {
                    string notification;
                    try
                    {
                        notification = CreateNotification(item);
                    }
                    catch (XmlException ex)
                    {
                        // The start event was not well-formed, for instance because a framework before
                        // 4.0 wrote a control character in the name of the test. The others still count.
                        log.Warning("Cancellation of item {0} is not reported, its {1} event is not well-formed: {2}", item.Id, item.Name, ex.Message);
                        continue;
                    }

                    listener.OnTestEvent(notification);
                }
            }
        }

        private string CreateNotification(InProgressItem item)
        {
            _notificationBuilder.Length = 0;
            var properties = item.ReadProperties();

            using (var stringWriter = new StringWriter(_notificationBuilder))
            {
                using (var writer = XmlWriter.Create(stringWriter, XmlWriterSettings))
                {
                    bool isSuite = item.Name == "start-suite";
                    writer.WriteStartElement(isSuite ? "test-suite" : "test-case");

                    if (isSuite)
                        writer.WriteAttributeString("type", properties["type"]);

                    writer.WriteAttributeString("id", properties["id"]);
                    writer.WriteAttributeString("name", properties["name"]);
                    writer.WriteAttributeString("fullname", properties["fullname"]);
                    writer.WriteAttributeString("result", "Failed");
                    writer.WriteAttributeString("label", "Cancelled");

                    writer.WriteStartElement("failure");
                    writer.WriteStartElement("message");
                    writer.WriteCData("Test run cancelled by user");
                    writer.WriteEndElement();
                    writer.WriteEndElement();

                    writer.WriteEndElement();
                }

                return stringWriter.ToString();
            }
        }

        void ITestEventListener.OnTestEvent(string report)
        {
            // The tracker sees every event of a run, so it reads only what it needs from each.
            TestEventHeader.Read(report, out string name, out string id);

            lock (_trackerLock)
            {
                switch (name)
                {
                    case "start-test":
                    case "start-suite":
                        if (id != null) // without an id, its completion could not be recognized
                            _itemsInProcess.Add(id, new InProgressItem(_itemOrderNumberCounter++, id, name, report));
                        break;

                    case "test-case":
                    case "test-suite":
                        if (id != null)
                            RemoveItem(id);

                        if (_itemsInProcess.Count == 0)
                            _allItemsComplete.Set();
                        break;
                }
            }
        }

        private void RemoveItem(string id)
        {
            _itemsInProcess.Remove(id);
        }
    }
}