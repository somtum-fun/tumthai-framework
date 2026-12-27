// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Input;
using osu.Framework.Input.Events;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.Handlers.Keyboard;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osuTK;
using osuTK.Input;

namespace osu.Framework.Tests.Input
{
    [HeadlessTest]
    public partial class TimestampedInputTest : ManualInputManagerTestScene
    {
        private bool originalUseTimestampedInput;
        private bool originalCoalesceMouseMotion;
        private bool originalPrioritizePointer;

        // Test steps run after [TearDown], so restoring there would leave the flags set.
        [OneTimeSetUp]
        public void SetUpFlags()
        {
            originalUseTimestampedInput = Framework.Input.InputManager.UseTimestampedInput;
            originalCoalesceMouseMotion = Framework.Input.InputManager.CoalesceMouseMotion;
            originalPrioritizePointer = Framework.Input.InputManager.PrioritizePointerBeforeKeyboard;
        }

        [OneTimeTearDown]
        public void TearDownFlags()
        {
            Framework.Input.InputManager.UseTimestampedInput = originalUseTimestampedInput;
            Framework.Input.InputManager.CoalesceMouseMotion = originalCoalesceMouseMotion;
            Framework.Input.InputManager.PrioritizePointerBeforeKeyboard = originalPrioritizePointer;
        }

        [Test]
        public void TestChronologicalMergeAcrossHandlers()
        {
            TestCustomInputManager customManager = null!;
            RecordingBox receiver = null!;
            TestKeyboardHandler keyboardHandler = null!;
            TestHandler mouseHandler = null!;

            AddStep("setup handlers", () =>
            {
                Framework.Input.InputManager.UseTimestampedInput = true;
                Framework.Input.InputManager.CoalesceMouseMotion = false;
                Framework.Input.InputManager.PrioritizePointerBeforeKeyboard = true;

                keyboardHandler = new TestKeyboardHandler();
                mouseHandler = new TestHandler();

                // Register keyboard handler BEFORE mouse handler to prove sorting uses timestamps, not registration order.
                customManager = new TestCustomInputManager
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = receiver = new RecordingBox { RelativeSizeAxes = Axes.Both },
                };
                customManager.AddTestHandler(keyboardHandler);
                customManager.AddTestHandler(mouseHandler);

                Child = customManager;
            });

            Vector2 p1 = Vector2.Zero;
            Vector2 p2 = Vector2.Zero;
            Vector2 p3 = Vector2.Zero;

            AddStep("enqueue out-of-order across handlers", () =>
            {
                p1 = receiver.ToScreenSpace(new Vector2(10, 10));
                p2 = receiver.ToScreenSpace(new Vector2(30, 30));
                p3 = receiver.ToScreenSpace(new Vector2(50, 50));

                receiver.Events.Clear();
                mouseHandler.Enqueue(new MousePositionAbsoluteInput { Position = p1 }, 1000);
                keyboardHandler.Enqueue(new KeyboardKeyInput(Key.Z, true), 2000);
                mouseHandler.Enqueue(new MousePositionAbsoluteInput { Position = p2 }, 3000);
                keyboardHandler.Enqueue(new KeyboardKeyInput(Key.Z, false), 4000);
            });

            AddAssert("events arrived in chronological order", () => receiver.Events, () => Is.EqualTo(new[]
            {
                ($"Move:({(int)p1.X},{(int)p1.Y})", 1000L),
                ("KeyDown:Z", 2000L),
                ($"Move:({(int)p2.X},{(int)p2.Y})", 3000L),
                ("KeyUp:Z", 4000L),
            }));

            AddStep("enqueue equal timestamps across mouse and keyboard", () =>
            {
                receiver.Events.Clear();
                keyboardHandler.Enqueue(new KeyboardKeyInput(Key.X, true), 5000);
                mouseHandler.Enqueue(new MousePositionAbsoluteInput { Position = p3 }, 5000);
            });

            AddAssert("pointer prioritized on equal timestamp", () => receiver.Events, () => Is.EqualTo(new[]
            {
                ($"Move:({(int)p3.X},{(int)p3.Y})", 5000L),
                ("KeyDown:X", 5000L),
            }));
        }

        [Test]
        public void TestTimestampPropagationAndIdleReset()
        {
            PassThroughInputManager passThrough = null!;
            HighFreqRecordingBox receiver = null!;

            AddStep("setup hierarchy", () =>
            {
                Framework.Input.InputManager.UseTimestampedInput = true;
                Framework.Input.InputManager.CoalesceMouseMotion = false;

                Child = passThrough = new PassThroughInputManager
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = receiver = new HighFreqRecordingBox { RelativeSizeAxes = Axes.Both },
                };
            });

            AddStep("send timestamped mouse move", () =>
            {
                receiver.MoveTimestamps.Clear();
                InputManager.Input(new MousePositionAbsoluteInput { Position = receiver.ToScreenSpace(new Vector2(42, 24)) }, 123456);
            });

            AddAssert("move propagated exact timestamp", () => receiver.MoveTimestamps.Contains(123456), () => Is.True);

            AddStep("clear and wait idle frame", () => receiver.MoveTimestamps.Clear());
            AddWaitStep("idle frame", 2);

            AddAssert("synthetic idle move has zero timestamp", () => receiver.MoveTimestamps.Count > 0 && receiver.MoveTimestamps.TrueForAll(ts => ts == 0), () => Is.True);
        }

        [Test]
        public void TestCoalesceMouseMotionPreservesLatestTimestampAndRespectsBarriers()
        {
            TestCustomInputManager customManager = null!;
            RecordingBox receiver = null!;
            TestHandler handler = null!;

            AddStep("setup coalescing manager", () =>
            {
                Framework.Input.InputManager.UseTimestampedInput = true;
                Framework.Input.InputManager.CoalesceMouseMotion = true;

                handler = new TestHandler();
                customManager = new TestCustomInputManager
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = receiver = new RecordingBox { RelativeSizeAxes = Axes.Both },
                };
                customManager.AddTestHandler(handler);
                Child = customManager;
            });

            Vector2 m1 = Vector2.Zero;
            Vector2 m2 = Vector2.Zero;
            Vector2 m3 = Vector2.Zero;
            Vector2 m4 = Vector2.Zero;

            AddStep("enqueue moves split by key press", () =>
            {
                m1 = receiver.ToScreenSpace(new Vector2(10, 10));
                m2 = receiver.ToScreenSpace(new Vector2(20, 20));
                m3 = receiver.ToScreenSpace(new Vector2(30, 30));
                m4 = receiver.ToScreenSpace(new Vector2(40, 40));

                receiver.Events.Clear();
                handler.Enqueue(new MousePositionAbsoluteInput { Position = m1 }, 100);
                handler.Enqueue(new MousePositionAbsoluteInput { Position = m2 }, 200);
                handler.Enqueue(new KeyboardKeyInput(Key.A, true), 300);
                handler.Enqueue(new MousePositionAbsoluteInput { Position = m3 }, 400);
                handler.Enqueue(new MousePositionAbsoluteInput { Position = m4 }, 500);
            });

            AddAssert("contiguous runs coalesced with latest timestamp", () => receiver.Events, () => Is.EqualTo(new[]
            {
                ($"Move:({(int)m2.X},{(int)m2.Y})", 200L),
                ("KeyDown:A", 300L),
                ($"Move:({(int)m4.X},{(int)m4.Y})", 500L),
            }));
        }

        [Test]
        public void TestDeferredPassThroughPreservesPendingMovesAndDefersReleaseSync()
        {
            DeferredPassThroughInputManager deferred = null!;

            Vector2 posA = Vector2.Zero;
            Vector2 posB = Vector2.Zero;

            AddStep("setup deferred pass-through", () =>
            {
                Framework.Input.InputManager.UseTimestampedInput = true;
                Framework.Input.InputManager.CoalesceMouseMotion = false;

                Child = deferred = new DeferredPassThroughInputManager
                {
                    RelativeSizeAxes = Axes.Both,
                };
            });

            AddStep("move to A and press key", () =>
            {
                posA = deferred.ToScreenSpace(new Vector2(10, 10));
                posB = deferred.ToScreenSpace(new Vector2(40, 40));
                InputManager.MoveMouseTo(posA);
                InputManager.PressKey(Key.K);
            });
            AddStep("flush key press", () => deferred.FlushAll());
            AddAssert("child has key pressed", () => deferred.CurrentState.Keyboard.Keys.IsPressed(Key.K), () => Is.True);

            AddStep("queue A->B->A moves and key release without flushing", () =>
            {
                deferred.DeferInputs = true;
                long ts = Stopwatch.GetTimestamp();
                InputManager.Input(new MousePositionAbsoluteInput { Position = posB }, ts);
                InputManager.Input(new MousePositionAbsoluteInput { Position = posA }, ts + 1);
                InputManager.Input(new KeyboardKeyInput(Key.K, false), ts + 2);
            });

            AddWaitStep("wait frame while inputs remain pending", 1);

            AddAssert("A->B->A moves were not skipped", () => deferred.QueuedCount, () => Is.EqualTo(3));
            AddAssert("release sync deferred while pending inputs exist", () => deferred.CurrentState.Keyboard.Keys.IsPressed(Key.K), () => Is.True);

            AddStep("flush queued inputs", () =>
            {
                deferred.DeferInputs = false;
                deferred.FlushAll();
            });

            AddAssert("key released after flush", () => deferred.CurrentState.Keyboard.Keys.IsPressed(Key.K), () => Is.False);
            AddAssert("final position restored", () => deferred.CurrentState.Mouse.Position, () => Is.EqualTo(posA));
        }

        private partial class TestCustomInputManager : CustomInputManager
        {
            public void AddTestHandler(InputHandler handler) => AddHandler(handler);
        }

        private class TestHandler : InputHandler
        {
            public override bool Initialize(GameHost host) => true;
            public override bool IsActive => true;

            public void Enqueue(IInput input, long timestamp) => EnqueueInput(input, timestamp, enforceMonotonic: false);
        }

        private class TestKeyboardHandler : KeyboardHandler
        {
            public override bool Initialize(GameHost host) => true;
            public override bool IsActive => true;

            public void Enqueue(IInput input, long timestamp) => EnqueueInput(input, timestamp, enforceMonotonic: false);
        }

        private partial class RecordingBox : Box
        {
            public readonly List<(string Kind, long Timestamp)> Events = new List<(string, long)>();

            protected override bool OnMouseMove(MouseMoveEvent e)
            {
                Events.Add(($"Move:({(int)e.ScreenSpaceMousePosition.X},{(int)e.ScreenSpaceMousePosition.Y})", e.Timestamp));
                return base.OnMouseMove(e);
            }

            protected override bool OnKeyDown(KeyDownEvent e)
            {
                Events.Add(($"KeyDown:{e.Key}", e.Timestamp));
                return false;
            }

            protected override void OnKeyUp(KeyUpEvent e)
            {
                Events.Add(($"KeyUp:{e.Key}", e.Timestamp));
                base.OnKeyUp(e);
            }
        }

        private partial class HighFreqRecordingBox : Box, IRequireHighFrequencyMousePosition
        {
            public readonly List<long> MoveTimestamps = new List<long>();

            protected override bool OnMouseMove(MouseMoveEvent e)
            {
                MoveTimestamps.Add(e.Timestamp);
                return base.OnMouseMove(e);
            }
        }

        private partial class DeferredPassThroughInputManager : PassThroughInputManager
        {
            private readonly Queue<(IInput Input, long Timestamp)> pending = new Queue<(IInput, long)>();
            private Vector2? lastQueuedPosition;

            public bool DeferInputs;

            public int QueuedCount => pending.Count;

            protected override bool HasPendingParentInputs => pending.Count > 0;

            protected override void ApplyParentInput(IInput input, UIEvent sourceEvent)
            {
                if (!DeferInputs)
                {
                    base.ApplyParentInput(input, sourceEvent);
                    return;
                }

                if (input is MousePositionAbsoluteInput absMove)
                {
                    Vector2 effective = lastQueuedPosition ?? CurrentState.Mouse.Position;
                    if (absMove.Position == effective)
                        return;

                    lastQueuedPosition = absMove.Position;
                }

                pending.Enqueue((input, sourceEvent.Timestamp));
            }

            public void FlushAll()
            {
                while (pending.Count > 0)
                {
                    var (input, ts) = pending.Dequeue();
                    ApplyInput(input, ts);
                }

                lastQueuedPosition = null;
            }
        }
    }
}
