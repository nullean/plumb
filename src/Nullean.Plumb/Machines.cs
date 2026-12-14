namespace Nullean.Plumb;

/// <summary>Returned by <see cref="ModuleBuilder{T,TId,TService}.Machine{TState,TTrigger}"/>: one action per trigger you map.</summary>
public sealed class MachineActions<T, TId, TService, TState, TTrigger> where T : class where TId : IParsable<TId> where TService : class where TState : notnull where TTrigger : notnull
{
	private readonly ModuleBuilder<T, TId, TService> _module;
	private readonly StateMachine<TState, TTrigger> _machine;
	private readonly Func<T, TState> _state;

	internal MachineActions(ModuleBuilder<T, TId, TService> module, StateMachine<TState, TTrigger> machine, Func<T, TState> state)
	{
		_module = module;
		_machine = machine;
		_state = state;
	}

	/// <summary>
	/// <c>POST /{route}/{id}/{name}</c>, named after the trigger: <c>SendBack</c> is <c>send-back</c>. The trigger must be an enum member or a
	/// literal: the generator reads it to write the typed route. Your call makes the move; this only says when it may be asked for.
	/// </summary>
	public ItemAction<T, TId, TService> Action(TTrigger trigger) => Guarded(_module.Action(Name(trigger)), trigger);

	/// <summary><inheritdoc cref="Action(TTrigger)" path="/summary"/> The body is a <typeparamref name="TInput"/>.</summary>
	public InputAction<T, TInput, TId, TService> Action<TInput>(TTrigger trigger) where TInput : class =>
		Guarded(_module.Action<TInput>(Name(trigger)), trigger);

	private TAction Guarded<TAction>(TAction action, TTrigger trigger) where TAction : Operation
	{
		var (machine, state) = (_machine, _state);
		action.Permits = item => machine.TryFire(state((T)item), trigger, out _);
		return action;
	}

	private string Name(TTrigger trigger)
	{
		if (!_machine.Triggers.Contains(trigger))
			throw new InvalidOperationException($"The state machine of {typeof(T).Name} never permits '{trigger}'.");
		return ModuleNames.Action(trigger.ToString()!);
	}
}
