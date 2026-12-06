using System;
using GamesByMalcs.Melvor2.Conditions;

namespace CombatOnlyGameModes.Features;

public sealed partial class RequirementRelaxer
{
    /// <summary>
    /// Stands in for a condition that is waived: always met, never changes, and describes itself as the original
    /// plus a note. Keeps the original's IsOr so the group's AND/OR structure and its view stay the same.
    /// </summary>
    sealed class WaivedCondition : Condition
    {
        public WaivedCondition(Condition original) : base(original.IsOr) => Original = original;

        public Condition Original { get; }

        public override bool IsMet => true;

        public override double ProgressPercent => 1.0;

        // Never raised: the state never changes. Adding and removing handlers is a no-op.
        public override event EventHandler<ConditionMetEventArgs>? Met { add { } remove { } }

        public override event EventHandler? Progressed { add { } remove { } }

        protected override string GetDescriptionText()
        {
            string original;
            try { original = Original.GetDescription(centered: false, coloured: false); }
            catch (Exception) { original = "Requirement"; }
            return $"{original} [i](not needed in combat-only modes)[/i]";
        }
    }
}
