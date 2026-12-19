using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using NUnit.Framework;
using UnityEngine;
using YLFramework.Binding;
using YLFramework.Pooling;
using YLFramework.Events;
using YLFramework.Singletons;

namespace YLFramework.Tests
{
    public class BindingContractTests
    {
        [Test]
        public void BorrowedPropertiesExposeOnlyObservationAndReturnIndependentSubscriptions()
        {
            var contract = typeof(IReadOnlyBindableProperty<int>);
            Assert.That(typeof(IEventSource).IsAssignableFrom(contract), Is.True);
            Assert.That(typeof(IEasyEvent).IsAssignableFrom(contract), Is.False);
            Assert.That(typeof(IOfPool).IsAssignableFrom(contract), Is.False);
            Assert.That(typeof(IPoolType).IsAssignableFrom(typeof(IBindableProperty<int>)), Is.False);
            Assert.That(contract.GetMethod("Unregister"), Is.Null);
            Assert.That(contract.GetProperty("Value").CanWrite, Is.False);

            var owner = new BindableProperty<int>(1);
            IReadOnlyBindableProperty<int> source = owner;
            using var mapped = source.Map(value => value * 2);
            Assert.That(mapped, Is.Not.InstanceOf<IOfPool>());
            Assert.That(mapped, Is.Not.InstanceOf<IPoolType>());
            var calls = 0;
            Action<int> handler = _ => calls++;
            var first = source.Register(handler);
            var second = source.Register(handler);
            first.Unregister();
            var changes = 0;
            var observer = ((IEventSource)mapped).Register(() => changes++);
            owner.Value = 2;
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(changes, Is.EqualTo(1));
            second.Unregister();
            observer.Unregister();
            owner.Value = 3;
            Assert.That(mapped.Value, Is.EqualTo(6));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(changes, Is.EqualTo(1));
        }

        private sealed class PooledValue
        {
        }

        private enum InitialValue
        {
            Default,
            Changed = 37
        }

        [Test]
        public void ReborrowWhileNotifyingInitialValue()
        {
            var property = BindableProperty<InitialValue>.Allocate();
            using var pool = SafeObjectPool<BindableProperty<InitialValue>>.Instance;
            var oldValues = new List<InitialValue>();
            var newValues = new List<InitialValue>();
            var registration = property.RegisterWithInitValue(value =>
            {
                oldValues.Add(value);
                if (oldValues.Count == 1)
                {
                    property.RecycleToCache();
                    var next = BindableProperty<InitialValue>.Allocate();
                    Assert.That(next, Is.SameAs(property));
                    next.Register(newValues.Add);
                }
            });

            property.Value = InitialValue.Changed;
            registration.Unregister();
            property.ForceNotify();
            property.RecycleToCache();
            CollectionAssert.AreEqual(new[] { InitialValue.Default }, oldValues);
            CollectionAssert.AreEqual(new[] { InitialValue.Changed, InitialValue.Changed }, newValues);
        }

        [Test]
        public void ClearingListenersDuringInitialNotificationKeepsPendingRegistration()
        {
            var property = new BindableProperty<int>();
            var calls = new List<int>();
            property.Register(_ => Assert.Fail("Cleared listener"));
            property.RegisterWithInitValue(value =>
            {
                calls.Add(value);
                property.UnregisterAll();
            });
            property.Value = 37;
            CollectionAssert.AreEqual(new[] { 0, 37 }, calls);
        }

        [Test]
        public void PlainPropertyKeepsNotificationsPrivateWithoutCreatingAnyPool()
        {
            Assert.That(SingletonProperty<SafeObjectPool<EasyEvent<PooledValue>>>.HasInstance, Is.False);
            var first = new BindableProperty<PooledValue>();
            var second = new BindableProperty<PooledValue>();
            var calls = 0;
            first.Register(_ => calls++);
            second.ForceNotify();
            Assert.That(calls, Is.Zero);
            first.ForceNotify();
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(SingletonProperty<SafeObjectPool<EasyEvent<PooledValue>>>.HasInstance, Is.False);
            Assert.That(SingletonProperty<SafeObjectPool<BindableProperty<PooledValue>>>.HasInstance, Is.False);
        }

        [Test]
        public void PooledPropertyClearsValueComparerAndListenersButRetainsItsOwnedEvent()
        {
            var property = BindableProperty<PooledValue>.Allocate();
            var pool = SafeObjectPool<BindableProperty<PooledValue>>.Instance;
            var events = SafeObjectPool<EasyEvent<PooledValue>>.Instance;
            try
            {
                var oldCalls = 0;
                Action<PooledValue> listener = _ => oldCalls++;
                var oldToken = property.Register(listener);
                property.SetValueWithoutCallback(new PooledValue());
                property.WithComparer((a, b) => true);
                var eventCount = events.CurStoreCount;
                BindableProperty<PooledValue>.Recycle(property);
                Assert.That(oldCalls, Is.Zero);
                Assert.That(property.Value, Is.Null);
                Assert.That(events.CurStoreCount, Is.EqualTo(eventCount));
                var next = BindableProperty<PooledValue>.Allocate();
                Assert.That(next, Is.SameAs(property));
                Assert.That(next.TrySetValue(new PooledValue()), Is.True);
                Assert.That(oldCalls, Is.Zero);
                var newCalls = 0;
                next.Register(listener);
                next.Register(_ => newCalls++);
                oldToken.Unregister();
                oldToken.Unregister();
                next.Value = new PooledValue();
                Assert.That(oldCalls, Is.EqualTo(1));
                Assert.That(newCalls, Is.EqualTo(1));
                var separate = events.Allocate();
                separate.Trigger(new PooledValue());
                Assert.That(oldCalls, Is.EqualTo(1));
                Assert.That(newCalls, Is.EqualTo(1));
                events.Recycle(separate);
                BindableProperty<PooledValue>.Recycle(next);
                Assert.Throws<InvalidOperationException>(() => BindableProperty<PooledValue>.Recycle(new BindableProperty<PooledValue>()));
            }
            finally
            {
                pool.Dispose();
                events.Dispose();
            }
        }

        private sealed class FirstSetProperty : BindableProperty<string>
        {
            private bool _hasSet;
            protected override bool IsSameValue(string value) => _hasSet && base.IsSameValue(value);
            protected override void SetValue(string value)
            {
                base.SetValue(value);
                _hasSet = true;
            }
        }

        [Test]
        public void OnceConsumedByEarlierListenersNestedNotificationDoesNotRunAgain()
        {
            var property = new BindableProperty<int>();
            var observed = new List<int>();
            property.Register(value =>
            {
                if (value == 1)
                {
                    property.Value = 2;
                }
            });
            var once = property.RegisterOnce(observed.Add);

            property.Value = 1;
            once.Unregister();
            property.Value = 3;

            CollectionAssert.AreEqual(new[] { 2 }, observed);
            Assert.That(property.RegisterOnce(null), Is.SameAs(new EventChannel<int>().RegisterOnce(null)));
        }

        [Test]
        public void RecycleDuringNotificationStopsOldSnapshotButKeepsNewOwnerUsable()
        {
            var property = new BindableProperty<int>();
            var observed = new List<string>();
            property.Register(value =>
            {
                observed.Add("old:" + value);
                property.OnRecycle();
                property.RegisterOnce(next => observed.Add("new:" + next));
                property.ForceNotify();
            });
            var oldToken = property.Register(_ => observed.Add("stale"));

            property.Value = 1;
            oldToken.Unregister();
            property.ForceNotify();

            Assert.That(property.Value, Is.Zero);
            CollectionAssert.AreEqual(new[] { "old:1", "new:0" }, observed);
        }

        [Test]
        public void CollectionEventsExposeSubscriptionsWithoutPublisherOwnership()
        {
            var list = new BindableList<int>();
            var dictionary = new BindableDictionary<string, int>();
            IEventSource[] sources =
            {
                list.OnAdd, list.OnRemove, list.OnMove, list.OnReplace, list.OnClear,
                list.OnCountChanged, list.OnChanged,
                dictionary.OnAdd, dictionary.OnRemove, dictionary.OnReplace, dictionary.OnClear,
                dictionary.OnCountChanged, dictionary.OnChanged
            };
            foreach (var source in sources)
            {
                Assert.That(source, Is.Not.InstanceOf<EventChannelBase>());
                Assert.That(source, Is.Not.InstanceOf<IEasyEvent>());
                Assert.That(source, Is.Not.InstanceOf<IDisposable>());
                Assert.That(source, Is.Not.InstanceOf<IOfPool>());
                Assert.That(source, Is.Not.InstanceOf<IPoolType>());
                foreach (var method in source.GetType().GetMethods(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    Assert.That(method.Name, Is.EqualTo("Register").Or.EqualTo("RegisterOnce"));
                }
            }

            Assert.That(list.OnAdd, Is.SameAs(list.OnAdd));
            Assert.That(dictionary.OnChanged, Is.SameAs(dictionary.OnChanged));

            var calls = 0;
            Action<int, int> handler = (_, _) => calls++;
            var first = list.OnAdd.Register(handler);
            var second = list.OnAdd.Register(handler);
            var once = list.OnAdd.RegisterOnce(handler);
            var observed = 0;
            var observer = ((IEventSource)list.OnAdd).Register(() => observed++);
            first.Unregister();
            first.Unregister();
            list.Add(1);
            list.Add(2);
            second.Unregister();
            once.Unregister();
            observer.Unregister();
            list.Add(3);
            Assert.That(calls, Is.EqualTo(3));
            Assert.That(observed, Is.EqualTo(2));
        }

        [Test]
        public void DictionaryDoesNotAdvertiseIncompleteSerializationCallbacks()
        {
            var type = typeof(BindableDictionary<string, int>);
            Assert.That(typeof(ISerializable).IsAssignableFrom(type), Is.False);
            Assert.That(typeof(IDeserializationCallback).IsAssignableFrom(type), Is.False);
            Assert.That(type.GetMethod("GetObjectData"), Is.Null);
            Assert.That(type.GetMethod("OnDeserialization"), Is.Null);
        }

        [Test]
        public void NonGenericDictionaryMatchesDictionaryForMissingAndInvalidKeysAndValues()
        {
            var owner = new BindableDictionary<string, int> { { "a", 1 } };
            IDictionary dictionary = owner;
            var notifications = 0;
            owner.OnChanged.Register(_ => notifications++);

            Assert.Throws<KeyNotFoundException>(() => _ = owner["missing"]);
            Assert.That(dictionary["missing"], Is.Null);
            Assert.That(dictionary[42], Is.Null);
            Assert.That(dictionary.Contains(42), Is.False);
            dictionary.Remove(42);
            dictionary.Remove("missing");
            Assert.Throws<ArgumentNullException>(() => _ = dictionary[null]);
            Assert.Throws<ArgumentNullException>(() => dictionary.Contains(null));
            Assert.Throws<ArgumentNullException>(() => dictionary.Remove(null));
            Assert.Throws<ArgumentNullException>(() => dictionary.Add(null, 2));
            Assert.Throws<ArgumentNullException>(() => dictionary[null] = 2);
            Assert.Throws<ArgumentNullException>(() => dictionary.Add("b", null));
            Assert.Throws<ArgumentNullException>(() => dictionary["a"] = null);
            Assert.Throws<ArgumentException>(() => dictionary.Add(42, 2));
            Assert.Throws<ArgumentException>(() => dictionary[42] = 2);
            Assert.Throws<ArgumentException>(() => dictionary.Add("b", "wrong"));
            Assert.Throws<ArgumentException>(() => dictionary["a"] = "wrong");
            Assert.Throws<ArgumentException>(() => dictionary.Add("a", 2));
            Assert.That(dictionary.Count, Is.EqualTo(1));
            Assert.That(dictionary["a"], Is.EqualTo(1));
            Assert.That(notifications, Is.Zero);
        }

        [Test]
        public void NonGenericDictionaryPreservesNullableValuesComparerAndNotificationOrder()
        {
            var owner = new BindableDictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
            IDictionary dictionary = owner;
            var observed = new List<string>();
            owner.OnAdd.Register((key, value) => observed.Add($"add:{key}:{value}"));
            owner.OnReplace.Register((key, before, after) => observed.Add($"replace:{key}:{before}:{after}"));
            owner.OnRemove.Register((key, value) => observed.Add($"remove:{key}:{value}"));
            owner.OnCountChanged.Register(count => observed.Add("count:" + count));
            owner.OnChanged.Register(change => observed.Add("changed:" + change.ChangeType));

            dictionary.Add("a", null);
            Assert.That(owner.ContainsKey("A"), Is.True);
            dictionary["A"] = 1;
            dictionary.Remove("a");
            using (owner.BeginBatchScope())
            {
                dictionary["b"] = 2;
                dictionary["b"] = null;
            }

            Assert.That(owner["B"], Is.Null);
            CollectionAssert.AreEqual(new[]
            {
                "add:a:", "count:1", "changed:Add",
                "replace:A::1", "changed:Replace",
                "remove:a:1", "count:0", "changed:Remove",
                "count:1", "changed:Reset"
            }, observed);
        }

        [Test]
        public void ListNotificationsKeepDataFirstOperationCountChangedOrderAndBatchReset()
        {
            var list = new BindableList<int>();
            var observed = new List<string>();
            list.OnAdd.Register((index, value) =>
            {
                Assert.That(list[index], Is.EqualTo(value));
                observed.Add("add:" + index + ":" + value);
            });
            list.OnReplace.Register((index, oldValue, newValue) =>
            {
                Assert.That(list[index], Is.EqualTo(newValue));
                observed.Add("replace:" + index + ":" + oldValue + ":" + newValue);
            });
            list.OnClear.Register(() =>
            {
                Assert.That(list, Is.Empty);
                observed.Add("clear");
            });
            list.OnCountChanged.Register(count =>
            {
                Assert.That(list.Count, Is.EqualTo(count));
                observed.Add("count:" + count);
            });
            list.OnChanged.Register(change => observed.Add("changed:" + change.ChangeType));

            list.Add(1);
            list[0] = 2;
            using (list.BeginBatchScope())
            {
                list.Add(3);
                using (list.BeginBatchScope())
                {
                    list.Add(4);
                }

                Assert.That(observed.Count, Is.EqualTo(5));
            }
            list.Clear();
            list.Clear();

            CollectionAssert.AreEqual(new[]
            {
                "add:0:1", "count:1", "changed:Add",
                "replace:0:1:2", "changed:Replace",
                "count:3", "changed:Reset",
                "clear", "count:0", "changed:Clear",
                "clear", "changed:Clear"
            }, observed);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NestedBatchDispatchesOnce(bool useDictionary)
        {
            var list = new BindableList<int>();
            var map = new BindableDictionary<int, int>();
            var observed = new List<string>();
            IDisposable Batch() => useDictionary ? map.BeginBatchScope() : list.BeginBatchScope();
            void Set(int value)
            {
                if (useDictionary)
                {
                    map[0] = value;
                }
                else if (list.Count > 0)
                {
                    list[0] = value;
                }
                else
                {
                    list.Add(value);
                }
            }

            void OnCount(int count)
            {
                observed.Add("count:" + count);
                Assert.That(list.IsNotificationSuspended || map.IsNotificationSuspended, Is.False);
                if (count == 1)
                {
                    using var nested = Batch();
                    Set(3);
                }
            }

            list.OnCountChanged.Register(OnCount);
            map.OnCountChanged.Register(OnCount);
            list.OnChanged.Register(change => observed.Add(change.ChangeType.ToString()));
            map.OnChanged.Register(change => observed.Add(change.ChangeType.ToString()));
            list.OnReplace.Register((_, _, _) => Assert.Fail("批量内不发单项替换。"));
            map.OnReplace.Register((_, _, _) => Assert.Fail("批量内不发单项替换。"));

            var empty = Batch();
            empty.Dispose();
            empty.Dispose();
            Assert.That(observed, Is.Empty);
            using (Batch())
            {
                Set(1);
                using (Batch())
                {
                    Set(2);
                }
                Assert.That(observed, Is.Empty);
            }
            Assert.That(observed, Is.EqualTo(new[] { "count:1", "Reset", "Reset" }));
            Assert.That(useDictionary ? map[0] : list[0], Is.EqualTo(3));
            observed.Clear();
            using (Batch())
            {
                if (useDictionary)
                {
                    map.Remove(0);
                }
                else
                {
                    list.RemoveAt(0);
                }
                Set(4);
            }
            Assert.That(observed, Is.EqualTo(new[] { "Reset" }));
            observed.Clear();
            using (Batch())
            {
                if (useDictionary)
                {
                    map.Clear();
                }
                else
                {
                    list.Clear();
                }
            }
            Assert.That(observed, Is.EqualTo(new[] { "count:0", "Reset" }));
            if (useDictionary)
            {
                Assert.Throws<InvalidOperationException>(map.EndBatch);
            }
            else
            {
                Assert.Throws<InvalidOperationException>(list.EndBatch);
            }
        }

        [Test]
        public void CollectionRoundtripKeepsDataWithoutObserversOrOpenBatch()
        {
            static T Roundtrip<T>(T source)
            {
                using var stream = new System.IO.MemoryStream();
                var serializer = new DataContractSerializer(typeof(T));
                serializer.WriteObject(stream, source);
                stream.Position = 0;
                return (T)serializer.ReadObject(stream);
            }

            var list = new BindableList<int>();
            var map = new BindableDictionary<string, int>();
            int calls = 0;
            list.OnChanged.Register(_ => calls++);
            map.OnChanged.Register(_ => calls++);
            using (list.BeginBatchScope())
            using (map.BeginBatchScope())
            {
                list.Add(7);
                map.Add("key", 9);
                var restoredList = Roundtrip(list);
                var restoredMap = Roundtrip(map);
                Assert.That(restoredList, Is.EqualTo(new[] { 7 }));
                Assert.That(restoredMap["key"], Is.EqualTo(9));
                Assert.That(restoredList.IsNotificationSuspended || restoredMap.IsNotificationSuspended, Is.False);
                restoredList.Clear();
                restoredMap.Clear();
                Assert.That(calls, Is.Zero);
            }
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void MappingSamplesAnExternalGetterOnlyOncePerNotification()
        {
            var reads = 0;
            var source = new CustomProperty<int>(() => ++reads);
            using var mapped = source.Map(value => value * 10);
            var observed = 0;
            source.Register(value => observed = value);

            Assert.That(mapped.Value, Is.EqualTo(10));
            source.ForceNotify();
            Assert.That(observed, Is.EqualTo(2));
            Assert.That(mapped.Value, Is.EqualTo(20));
            Assert.That(reads, Is.EqualTo(2));
        }

        [Test]
        public void CovariantMappingKeepsTheLatestSampleAcrossNestedNotifications()
        {
            var reads = 0;
            var source = new CustomProperty<string>(() => (++reads).ToString());
            source.Register(value =>
            {
                if (value == "2")
                {
                    source.ForceNotify();
                }
            });
            IReadOnlyBindableProperty<object> borrowed = source;
            using var mapped = borrowed.Map(value => value.ToString());
            var observed = new List<string>();
            mapped.Register(observed.Add);

            source.ForceNotify();
            Assert.That(reads, Is.EqualTo(3));
            Assert.That(mapped.Value, Is.EqualTo("3"));
            CollectionAssert.AreEqual(new[] { "3" }, observed);
        }

        [Test]
        public void NestedInitialMappingBypassesTheTargetComparer()
        {
            var previous = BindableProperty<float>.Comparer;
            try
            {
                BindableProperty<float>.Comparer = (left, right) => true;
                var source = new BindableProperty<int>(1);
                using var mapped = source.Map(value =>
                {
                    if (value == 1)
                    {
                        source.Value = 2;
                    }
                    return value * 10f;
                });

                Assert.That(mapped.Value, Is.EqualTo(20f));
                source.Value = 3;
                Assert.That(mapped.Value, Is.EqualTo(20f));
            }
            finally
            {
                BindableProperty<float>.Comparer = previous;
            }
        }

        [Test]
        public void MappingRetainsLatestValueWhenAnEarlierListenerWritesToTheSource()
        {
            var source = new BindableProperty<int>();
            source.Register(value =>
            {
                if (value == 1)
                {
                    source.Value = 2;
                }
            });
            using var mapped = source.Map(value => value * 10);
            var observed = new List<int>();
            mapped.Register(observed.Add);

            source.Value = 1;
            Assert.That(source.Value, Is.EqualTo(2));
            Assert.That(mapped.Value, Is.EqualTo(20));
            CollectionAssert.AreEqual(new[] { 20 }, observed);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MappingDoesNotOverwriteNestedSelectorResult(bool duringConstruction)
        {
            var source = new BindableProperty<int>(duringConstruction ? 1 : 0);
            using var mapped = source.Map(value =>
            {
                if (value == 1)
                {
                    source.Value = 2;
                }
                return value * 10;
            });
            if (!duringConstruction)
            {
                source.Value = 1;
            }

            Assert.That(source.Value, Is.EqualTo(2));
            Assert.That(mapped.Value, Is.EqualTo(20));
            source.Value = 3;
            Assert.That(mapped.Value, Is.EqualTo(30));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TargetComparerCannotCommitAnObsoleteMapping(bool dispose)
        {
            var previous = BindableProperty<float>.Comparer;
            var source = new BindableProperty<int>(1);
            using var mapped = source.Map(value => value * 10f);
            var observed = new List<float>();
            mapped.Register(observed.Add);
            try
            {
                BindableProperty<float>.Comparer = (candidate, current) =>
                {
                    if (candidate == 20f)
                    {
                        if (dispose)
                        {
                            mapped.Dispose();
                        }
                        else
                        {
                            source.Value = 3;
                        }
                    }
                    return candidate == current;
                };

                source.Value = 2;
                Assert.That(mapped.IsDisposed, Is.EqualTo(dispose));
                Assert.That(mapped.Value, Is.EqualTo(dispose ? 10f : 30f));
                CollectionAssert.AreEqual(dispose ? Array.Empty<float>() : new[] { 30f }, observed);

                source.Value = 4;
                Assert.That(mapped.Value, Is.EqualTo(dispose ? 10f : 40f));
            }
            finally
            {
                BindableProperty<float>.Comparer = previous;
            }
        }

        [Test]
        public void InitialMappingFailureLeavesNoSourceListener()
        {
            var source = new BindableProperty<int>();
            var calls = 0;
            Assert.Throws<InvalidOperationException>(() => source.Map<int, int>(_ =>
            {
                calls++;
                throw new InvalidOperationException();
            }));

            source.Value = 1;
            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void DisposingInsideSelectorKeepsThePreviousMappedValue()
        {
            var source = new BindableProperty<int>(1);
            MappedProperty<int, int> mapped = null;
            mapped = source.Map(value =>
            {
                if (value == 2)
                {
                    mapped.Dispose();
                }
                return value * 10;
            });

            source.Value = 2;
            Assert.That(mapped.IsDisposed, Is.True);
            Assert.That(mapped.Value, Is.EqualTo(10));
        }

        [Test]
        public void DisposedMappingIgnoresCapturedSourceCallbackButRetainsTargetListeners()
        {
            var source = new BindableProperty<int>(1);
            MappedProperty<int, int> mapped = null;
            source.Register(_ => mapped.Dispose());
            mapped = source.Map(value => value * 2);
            var observed = new List<int>();
            var token = mapped.RegisterWithInitValue(observed.Add);

            source.Value = 2;
            Assert.That(mapped.IsDisposed, Is.True);
            Assert.That(mapped.Value, Is.EqualTo(2));
            mapped.ForceNotify();
            mapped.Dispose();
            token.Unregister();
            source.Value = 3;
            mapped.ForceNotify();

            CollectionAssert.AreEqual(new[] { 2, 2 }, observed);
        }

        [Test]
        public void InitialCallbackReadsCurrentExternalValueOnceAndSkipsNullCallback()
        {
            var reads = 0;
            var source = new CustomProperty<int>(() => ++reads);
            var observed = new List<int>();
            source.RegisterWithInitValue(null).Unregister();
            Assert.That(reads, Is.Zero);
            var listener = source.RegisterWithInitValue(observed.Add);
            Assert.That(reads, Is.EqualTo(1));
            source.ForceNotify();
            listener.Unregister();
            source.ForceNotify();
            CollectionAssert.AreEqual(new[] { 1, 2 }, observed);
        }

        [Test]
        public void FailedInitialReadOrCallbackDoesNotRegisterListener()
        {
            var failure = new InvalidOperationException();
            var shouldThrow = true;
            var source = new CustomProperty<int>(() => shouldThrow ? throw failure : 42);
            var calls = 0;
            Assert.That(Assert.Throws<InvalidOperationException>(
                () => source.RegisterWithInitValue(_ => calls++)), Is.SameAs(failure));
            shouldThrow = false;
            Assert.That(Assert.Throws<InvalidOperationException>(
                () => source.RegisterWithInitValue(_ => throw failure)), Is.SameAs(failure));
            source.ForceNotify();
            Assert.That(calls, Is.Zero);
        }

        [Test]
        public void InitialCallbackPrecedesSubscriptionAndSameValuesDoNotNotify()
        {
            var property = new BindableProperty<string>("first");
            var observed = new List<string>();
            var token = property.RegisterWithInitValue(value =>
            {
                observed.Add(value);
                if (value == "first")
                {
                    property.Value = "second";
                }
            });
            property.Value = "second";
            property.Value = "third";
            property.Value = null;
            property.Value = null;
            CollectionAssert.AreEqual(new[] { "first", "third", null }, observed);
            token.Unregister();
            token.Unregister();
            property.Value = "fourth";
            Assert.That(observed.Count, Is.EqualTo(3));
        }

        [Test]
        public void InstanceComparerDoesNotChangeOtherPropertiesOrStaticComparer()
        {
            var previous = BindableProperty<string>.Comparer;
            var custom = new BindableProperty<string>("audio").WithComparer(
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
            var ordinary = new BindableProperty<string>("audio");
            Assert.That(custom.TrySetValue("AUDIO"), Is.False);
            Assert.That(ordinary.TrySetValue("AUDIO"), Is.True);
            Assert.That(BindableProperty<string>.Comparer, Is.SameAs(previous));
        }

        [Test]
        public void SilentSetForceNotifyAndDuplicateUnregisterKeepTheirContracts()
        {
            var property = new BindableProperty<int>(1);
            var observed = new List<int>();
            Action<int> listener = observed.Add;
            var first = property.Register(listener);
            var second = property.Register(listener);
            property.SetValueWithoutCallback(2);
            Assert.That(property.Value, Is.EqualTo(2));
            Assert.That(observed, Is.Empty);
            Assert.That(property.TrySetValue(2), Is.False);
            property.ForceNotify();
            first.Unregister();
            property.Value = 3;
            property.UnregisterAll();
            second.Unregister();
            property.Value = 4;
            CollectionAssert.AreEqual(new[] { 2, 2, 3 }, observed);
        }

        [Test]
        public void ComparisonHookCanNotifyFirstEqualValueWithoutChangingDefaultPolicy()
        {
            var property = new FirstSetProperty();
            var calls = 0;
            property.Register(_ => calls++);
            Assert.That(property.TrySetValue(null), Is.True);
            Assert.That(property.TrySetValue(null), Is.False);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(new BindableProperty<string>().TrySetValue(null), Is.False);
        }

        [TestCase(-1, false)]
        [TestCase(0, false)]
        [TestCase(1, true)]
        [TestCase(2, false)]
        public void PlayerPrefsBoolRetainsZeroOneEncoding(int stored, bool expected)
        {
            var key = "YL.Binding.Tests." + Guid.NewGuid().ToString("N");
            try
            {
                var defaults = new PlayerPrefsBoolProperty(key, true);
                Assert.That(defaults.Value, Is.True);
                Assert.That(defaults.HasKey, Is.False);
                PlayerPrefs.SetInt(key, stored);
                var property = new PlayerPrefsBoolProperty(key, true);
                Assert.That(property.Value, Is.EqualTo(expected));
                property.Value = !expected;
                Assert.That(PlayerPrefs.GetInt(key), Is.EqualTo(expected ? 0 : 1));
                Assert.That(new PlayerPrefsBoolProperty(key).Value, Is.EqualTo(!expected));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void PlayerPrefsFloatWritesBeforeNotificationAndSilentSetDoesNotPersist()
        {
            var key = "YL.Binding.Tests." + Guid.NewGuid().ToString("N");
            try
            {
                var property = new PlayerPrefsFloatProperty(key, .75f);
                property.WithComparer((a, b) => a.Equals(b));
                Assert.That(property.Value, Is.EqualTo(.75f));
                Assert.That(property.HasKey, Is.False);
                var calls = 0;
                property.Register(value =>
                {
                    calls++;
                    Assert.That(property.Value, Is.EqualTo(value));
                    Assert.That(PlayerPrefs.GetFloat(key), Is.EqualTo(value));
                });
                var changed = .75f + .0000001f;
                property.Value = changed;
                property.Value = changed;
                property.SetValueWithoutCallback(.5f);
                Assert.That(property.Value, Is.EqualTo(.5f));
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(new PlayerPrefsFloatProperty(key).Value, Is.EqualTo(changed));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void PlayerPrefsReloadAndDeleteDoNotWriteBackButReentrantChangesDo()
        {
            var key = "YL.Binding.Tests." + Guid.NewGuid().ToString("N");
            try
            {
                var property = new PlayerPrefsIntProperty(key, 3);
                property.Value = 4;
                PlayerPrefs.SetInt(key, 5);
                property.Reload();
                Assert.That(property.Value, Is.EqualTo(5));
                property.Delete();
                Assert.That(property.Value, Is.EqualTo(3));
                Assert.That(property.HasKey, Is.False);
                property.Register(value =>
                {
                    if (value == 6)
                    {
                        property.Value = 7;
                    }
                });
                PlayerPrefs.SetInt(key, 6);
                property.Reload();
                Assert.That(PlayerPrefs.GetInt(key), Is.EqualTo(7));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }
    }
}
