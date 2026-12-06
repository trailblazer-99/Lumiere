using System;

namespace Lumiere.Domain.Streaming.Policies;

public enum StreamSessionState
{
    Idle = 0,
    ResolvingPeer = 1,
    IceNegotiating = 2,
    Handshaking = 3,
    PreflightProbing = 4,
    ActiveDirect = 5,
    ActiveHybrid = 6,
    ActiveVariable = 7,
    Reconnecting = 8,
    TornDown = 9,
    Failed = 10
}

/// <summary>
/// Thread-safe state machine governing stream lifecycle transitions from discovery through teardown.
/// </summary>
public sealed class SessionStateMachine
{
    private readonly object _sync = new();
    private StreamSessionState _state = StreamSessionState.Idle;

    public StreamSessionState CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public bool TryTransition(StreamSessionState nextState)
    {
        lock (_sync)
        {
            if (!IsValidTransition(_state, nextState))
            {
                return false;
            }

            _state = nextState;
            return true;
        }
    }

    public void TransitionOrThrow(StreamSessionState nextState)
    {
        lock (_sync)
        {
            if (!IsValidTransition(_state, nextState))
            {
                throw new InvalidOperationException($"Invalid stream session state transition: {_state} -> {nextState}.");
            }

            _state = nextState;
        }
    }

    public static bool IsValidTransition(StreamSessionState current, StreamSessionState next)
    {
        if (current == next)
        {
            return true;
        }

        if (next is StreamSessionState.TornDown or StreamSessionState.Failed)
        {
            return true;
        }

        return current switch
        {
            StreamSessionState.Idle => next is StreamSessionState.ResolvingPeer or StreamSessionState.Handshaking,
            StreamSessionState.ResolvingPeer => next is StreamSessionState.IceNegotiating or StreamSessionState.Handshaking,
            StreamSessionState.IceNegotiating => next is StreamSessionState.Handshaking or StreamSessionState.Reconnecting,
            StreamSessionState.Handshaking => next is StreamSessionState.PreflightProbing or StreamSessionState.Reconnecting,
            StreamSessionState.PreflightProbing => next is StreamSessionState.ActiveDirect or StreamSessionState.ActiveHybrid or StreamSessionState.ActiveVariable,
            StreamSessionState.ActiveDirect => next is StreamSessionState.ActiveHybrid or StreamSessionState.ActiveVariable or StreamSessionState.Reconnecting,
            StreamSessionState.ActiveHybrid => next is StreamSessionState.ActiveDirect or StreamSessionState.ActiveVariable or StreamSessionState.Reconnecting,
            StreamSessionState.ActiveVariable => next is StreamSessionState.ActiveDirect or StreamSessionState.ActiveHybrid or StreamSessionState.Reconnecting,
            StreamSessionState.Reconnecting => next is StreamSessionState.PreflightProbing or StreamSessionState.ActiveDirect or StreamSessionState.ActiveHybrid or StreamSessionState.ActiveVariable,
            StreamSessionState.TornDown => next is StreamSessionState.Idle,
            StreamSessionState.Failed => next is StreamSessionState.Idle or StreamSessionState.ResolvingPeer,
            _ => false
        };
    }
}
