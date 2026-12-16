using System.Collections.Immutable;
using System.Globalization;
using DeckSim.Kernel;

namespace DeckSim;

/// <summary>
/// One Monte Carlo trial of the turn state machine (section 3). Unverified shell code: it owns the mutable
/// zones and the random numbers, and calls the proved kernel for every rule that decides a number.
/// </summary>
public sealed class Simulator
{
    private const int CommandZoneIndex = 5;

    private readonly Deck deck;
    private readonly SimOptions options;
    private readonly SeededRng shuffleRng;
    private readonly SeededRng disruptionRng;
    private readonly Action<string>? trace;

    private readonly List<Card> library = [];
    private readonly List<Card> hand = [];
    private readonly List<Card> battlefield = [];
    private readonly List<Card> graveyard = [];
    private readonly List<Card> exile = [];
    private readonly List<Card> commandZone = [];
    private readonly HashSet<int> summoningSick = [];

    private int turn;
    private int mana;
    private int treasureTokens;
    private int fodderTokens;
    private int commanderTax;
    private int rampFromSpells;
    private bool landPlayed;
    private int landsPlayedThisTurn;
    private int combatTenths;
    private int drainTenths;
    private double synergy;
    private int deadDrawTurns;
    private int checks;
    private int resilienceSumMilli;
    private int mulligans;
    private int commanderCasts;
    private int terraReanimations;

    public Simulator(Deck deck, int seed, SimOptions? options = null, Action<string>? trace = null)
    {
        this.deck = deck;
        this.options = options ?? new SimOptions();
        shuffleRng = SeededRng.ForStream(seed, stream: 1);
        disruptionRng = SeededRng.ForStream(seed, stream: 2);
        this.trace = trace;
    }

    private Card Commander => deck.Commander;

    public TrialResult Run()
    {
        Initialise();
        Check("Phase 0");

        var history = ImmutableArray.CreateBuilder<int>(options.MaxTurns);
        for (turn = 1; turn <= options.MaxTurns; turn++)
        {
            Log($"-- Turn {turn}");
            UntapAndUpkeep();
            Check("Phase 1");
            Draw(1);
            Check("Phase 2");
            MainPhase();
            Check("Phase 3");
            Combat();
            Check("Phase 4");
            SacrificeEngine();
            Check("Phase 5");
            ScoreDeadDraws();
            history.Add(combatTenths + drainTenths);
            if (turn < options.MaxTurns)
            {
                OpponentCycle();
                Check("Phase 6");
            }
        }

        return Score(history.MoveToImmutable());
    }

    // ---- Phase 0 -------------------------------------------------------------------------------

    private void Initialise()
    {
        library.AddRange(deck.Library);
        Shuffle(library);
        commandZone.Add(Commander);
        DrawOpeningHand();

        while (!IsKeepable() && mulligans < 2)
        {
            mulligans++;
            library.AddRange(hand);
            hand.Clear();
            Shuffle(library);
            DrawOpeningHand();
        }

        // London mulligan: bottom one card per mulligan, highest mana value non-lands first.
        var toBottom = hand.OrderBy(c => c.IsLand).ThenByDescending(c => c.ManaValue).Take(mulligans).ToList();
        foreach (var card in toBottom)
        {
            hand.Remove(card);
            library.Add(card);
        }

        Log($"Opening hand ({mulligans} mulligans): {string.Join(", ", hand)}");
    }

    private void DrawOpeningHand()
    {
        for (var i = 0; i < 7; i++)
        {
            hand.Add(PopTop());
        }
    }

    private bool IsKeepable()
    {
        var lands = hand.Count(c => c.IsLand);
        return lands is >= 2 and <= 5;
    }

    // ---- Phase 1 and 2 -------------------------------------------------------------------------

    private void UntapAndUpkeep()
    {
        summoningSick.Clear();
        landPlayed = false;
        landsPlayedThisTurn = 0;
        mana = ManaSources();
    }

    private int ManaSources() =>
        battlefield.Count(c => c.IsLand) + battlefield.Count(c => c.Has(Tag.Ramp)) + rampFromSpells;

    private void Draw(int count)
    {
        for (var i = 0; i < count && library.Count > 0; i++)
        {
            hand.Add(PopTop());
        }
    }

    // ---- Phase 3 -------------------------------------------------------------------------------

    private void MainPhase()
    {
        PlayLand();
        DeployCommander();

        while (true)
        {
            var castable = hand
                .Where(c => !c.IsLand && !c.IsHeldInteraction && c.ManaValue <= mana + treasureTokens)
                .ToList();
            if (castable.Count == 0)
            {
                return;
            }

            var best = castable
                .OrderByDescending(SynergyPotential)
                .ThenByDescending(c => c.ManaValue)
                .ThenBy(c => c.Id)
                .First();
            Pay(best.ManaValue);
            hand.Remove(best);
            Log($"Cast {best} (mv {best.ManaValue})");
            Resolve(best);
        }
    }

    private void PlayLand()
    {
        if (landPlayed)
        {
            return;
        }

        var land = hand.FirstOrDefault(c => c.IsLand);
        if (land is null)
        {
            return;
        }

        hand.Remove(land);
        battlefield.Add(land);
        mana++;
        landPlayed = true;
        landsPlayedThisTurn++;
    }

    private void DeployCommander()
    {
        var cost = Commander.ManaValue + commanderTax;
        if (!commandZone.Contains(Commander) || mana + treasureTokens < cost)
        {
            return;
        }

        Pay(cost);
        commandZone.Remove(Commander);
        commanderCasts++;
        Log($"Cast commander {Commander} for {cost}");
        EnterBattlefield(Commander);
    }

    /// <summary>How many synergy edges a card would close with what is already on the board.</summary>
    private double SynergyPotential(Card card)
    {
        var board = new BoardEdges(
            Outlets: battlefield.Count(c => c.Has(Tag.SacOutlet)),
            Payoffs: battlefield.Count(c => c.Has(Card.DeathPayoffs)),
            Bodies: fodderTokens + battlefield.Count(c => c != Commander && c.Has(Tag.Fodder | Tag.EtbValue)),
            TerraActive: commandZone.Contains(Commander) || battlefield.Contains(Commander),
            Reanimators: battlefield.Count(c => c.Has(Tag.Reanimate)) + hand.Count(c => c.Has(Tag.Reanimate)),
            GraveCreatures: graveyard.Count(c => c.IsCreature));

        var ramp = card.Has(Tag.Ramp) && turn <= 4 ? 1 : 0;
        return SacrificeEdges(card, board) + GraveyardEdges(card, board) + ramp + (card.StrategicWeight - 1.0);
    }

    /// <summary>Edges of the sacrifice engine: outlets, death payoffs and bodies to sacrifice.</summary>
    private static int SacrificeEdges(Card card, BoardEdges board)
    {
        var score = 0;
        if (card.Has(Tag.SacOutlet))
        {
            score += board.Payoffs + Math.Min(board.Bodies, 2);
        }

        if (card.Has(Card.DeathPayoffs))
        {
            score += board.Outlets + Math.Min(board.Bodies, 2);
        }

        if (card.Has(Tag.Fodder))
        {
            score += board.Outlets + board.Payoffs;
        }

        if (card.Has(Tag.SelfSac))
        {
            score += board.Payoffs + board.TerraBonus(card);
        }

        return score;
    }

    /// <summary>Edges of the graveyard plan: filling the graveyard, and what returns from it.</summary>
    private static int GraveyardEdges(Card card, BoardEdges board)
    {
        var score = 0;
        if (card.Has(Tag.Mill | Tag.Loot))
        {
            score += (board.TerraActive ? 1 : 0) + board.Reanimators;
        }

        if (card.Has(Tag.Reanimate))
        {
            score += Math.Min(board.GraveCreatures, 3);
        }

        if (card.Has(Tag.EtbValue))
        {
            score += board.TerraBonus(card) + board.Outlets;
        }

        return score;
    }

    private void Pay(int cost)
    {
        var payment = ManaRules.Pay(mana, treasureTokens, cost);
        if (!payment.IsSuccess)
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"INV-3: paid {cost} with only {mana} mana and {treasureTokens} Treasures."));
        }

        mana = payment.Value.PoolAfter;
        treasureTokens = payment.Value.TreasuresAfter;
    }

    /// <summary>Moves a cast card to its zone and resolves its tags.</summary>
    private void Resolve(Card card)
    {
        if (card.IsPermanent)
        {
            EnterBattlefield(card);
        }
        else
        {
            graveyard.Add(card);
            ResolveTags(card);
            if (card.Has(Tag.Ramp))
            {
                rampFromSpells++;
                mana++;
            }
        }
    }

    private void EnterBattlefield(Card card)
    {
        battlefield.Add(card);
        if (card.IsCreature && !HasteActive())
        {
            summoningSick.Add(card.Id);
        }

        if (card.Has(Tag.Ramp))
        {
            mana++;
        }

        ResolveTags(card);

        if (card.Has(Tag.SelfSac) && battlefield.Contains(card))
        {
            Log($"{card} sacrifices itself");
            Die(card, cause: card);
        }
    }

    private void ResolveTags(Card card)
    {
        if (card.Has(Tag.Fodder))
        {
            fodderTokens++;
        }

        if (card.Has(Tag.Mill))
        {
            Mill(options.MillCount, card);
        }

        if (card.Has(Tag.Loot))
        {
            Loot(options.LootCount, card);
        }

        if (card.Has(Tag.EtbValue))
        {
            ScoreEvent([card]);
            Draw(1);
        }

        if (card.Has(Tag.Reanimate))
        {
            var target = graveyard
                .Where(c => c.IsCreature)
                .OrderByDescending(c => c.TagCount)
                .ThenByDescending(c => c.Power)
                .FirstOrDefault();
            if (target is not null)
            {
                Reanimate(target, card);
            }
        }
    }

    private void Mill(int count, Card source)
    {
        var milled = 0;
        var legal = 0;
        for (var i = 0; i < count && library.Count > 0; i++)
        {
            var card = PopTop();
            MoveToGraveyardOrCommandZone(card);
            milled++;
            legal += card.IsTerraLegal ? 1 : 0;
        }

        if (legal > 0)
        {
            ScoreEvent([source]);
        }

        Log($"{source} mills {milled} ({legal} Terra targets)");
    }

    private void Loot(int count, Card source)
    {
        Draw(count);
        var landsInHand = hand.Count(c => c.IsLand);
        var castCeiling = ManaSources() + treasureTokens + 1;
        var discards = hand
            .OrderByDescending(c => DiscardPriority(c, landsInHand, castCeiling))
            .ThenByDescending(c => c.TagCount)
            .ThenBy(c => c.Id)
            .Take(count)
            .ToList();
        var legal = 0;
        foreach (var card in discards)
        {
            hand.Remove(card);
            graveyard.Add(card);
            legal += card.IsTerraLegal ? 1 : 0;
        }

        if (legal > 0)
        {
            ScoreEvent([source]);
        }

        Log($"{source} discards {string.Join(", ", discards)}");
    }

    /// <summary>What a loot discards first: Terra targets, then spare lands, then cards too costly to cast soon.</summary>
    private static int DiscardPriority(Card card, int landsInHand, int castCeiling)
    {
        if (card.IsTerraLegal)
        {
            return 3;
        }

        if (card.IsLand && landsInHand > 2)
        {
            return 2;
        }

        return card.ManaValue > castCeiling ? 1 : 0;
    }

    private void Reanimate(Card target, Card source)
    {
        graveyard.Remove(target);
        Log($"{source} returns {target}");
        ScoreEvent(target.Has(Tag.EtbValue) ? [source, target] : [source]);
        EnterBattlefield(target);
        if (source == Commander)
        {
            // Terra returns the card tapped, after attackers are declared: it cannot attack this turn.
            summoningSick.Add(target.Id);
        }
    }

    // ---- Phase 4 -------------------------------------------------------------------------------

    private void Combat()
    {
        var attackers = battlefield.Where(c => c.IsCreature && !summoningSick.Contains(c.Id)).ToList();
        if (attackers.Count == 0)
        {
            return;
        }

        if (attackers.Contains(Commander))
        {
            TerraTrigger();
        }

        foreach (var attacker in attackers.Where(a => a.Has(Tag.Mill) && battlefield.Contains(a)))
        {
            Mill(options.MillCount, attacker);
        }

        var enablers = battlefield.Count(c => c.Has(Tag.EvasionEnabler));
        var evasive = attackers.Where(a => a.Has(Tag.Evasion)).ToList();
        var boosted = attackers
            .Where(a => !a.Has(Tag.Evasion))
            .OrderByDescending(a => a.Power)
            .Take(enablers)
            .ToList();
        var damage = 0;
        foreach (var attacker in attackers.Where(a => battlefield.Contains(a)))
        {
            var perPower = evasive.Contains(attacker) || boosted.Contains(attacker)
                ? Scoring.EvasiveTenthsPerPower
                : Scoring.PlainTenthsPerPower;
            damage += attacker.Power * perPower;
        }

        combatTenths += damage;
        Log($"Attack with {attackers.Count}: {damage / 10.0} damage (total pressure {(combatTenths + drainTenths) / 10.0})");
    }

    private void TerraTrigger()
    {
        Mill(TerraRules.TranceMill, Commander);
        if (mana + treasureTokens < TerraRules.ReanimateCost)
        {
            return;
        }

        var target = graveyard
            .Where(c => TerraRules.IsTerraLegal(c.Type, c.Power))
            .OrderByDescending(c => c.TagCount)
            .ThenByDescending(c => c.Power)
            .ThenBy(c => c.Id)
            .FirstOrDefault();
        if (target is null)
        {
            return;
        }

        if (!(target.IsCreature && target.Power <= TerraRules.MaxReanimatePower))
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"VC-3: Terra tried to return {target} (power {target.Power})."));
        }

        Pay(TerraRules.ReanimateCost);
        terraReanimations++;
        Reanimate(target, Commander);
    }

    // ---- Phase 5 -------------------------------------------------------------------------------

    private void SacrificeEngine()
    {
        var outlet = battlefield.FirstOrDefault(c => c.Has(Tag.SacOutlet));
        if (outlet is null || !battlefield.Exists(c => c.Has(Card.DeathPayoffs)))
        {
            return;
        }

        if (fodderTokens > 0)
        {
            Log($"{outlet} sacrifices a token");
            DieToken(cause: outlet);
            return;
        }

        var victim = battlefield
            .Where(c => c.IsCreature && c != Commander && c.Has(Tag.Fodder | Tag.EtbValue) && !c.Has(Tag.SacOutlet | Card.DeathPayoffs))
            .OrderBy(c => c.ManaValue)
            .ThenBy(c => c.Id)
            .FirstOrDefault();
        if (victim is not null)
        {
            Log($"{outlet} sacrifices {victim}");
            Die(victim, cause: outlet);
        }
    }

    // ---- Deaths --------------------------------------------------------------------------------

    private List<Card> Payoffs() => [.. battlefield.Where(c => c.Has(Card.DeathPayoffs))];

    private void Die(Card card, Card? cause, List<Card>? payoffs = null)
    {
        payoffs ??= Payoffs();
        FireDeathTriggers(payoffs, isToken: false, cause);
        battlefield.Remove(card);
        summoningSick.Remove(card.Id);
        MoveToGraveyardOrCommandZone(card);
    }

    private void DieToken(Card? cause, List<Card>? payoffs = null)
    {
        payoffs ??= Payoffs();
        fodderTokens--;
        FireDeathTriggers(payoffs, isToken: true, cause);
    }

    private void FireDeathTriggers(List<Card> payoffs, bool isToken, Card? cause)
    {
        foreach (var payoff in payoffs)
        {
            if (payoff.Has(Tag.DeathDraw))
            {
                Draw(1);
            }

            if (payoff.Has(Tag.DeathDrain))
            {
                drainTenths += options.DrainTenthsPerTrigger;
            }

            if (payoff.Has(Tag.DeathMana) && !isToken)
            {
                treasureTokens++;
            }
        }

        var triggered = new List<Card>(payoffs);
        if (cause is not null && !triggered.Contains(cause))
        {
            triggered.Add(cause);
        }

        ScoreEvent(triggered);
    }

    /// <summary>INV-2: the commander never stays in the graveyard or exile; it returns to the command zone.</summary>
    private void MoveToGraveyardOrCommandZone(Card card)
    {
        if (card == Commander)
        {
            commandZone.Add(card);
            commanderTax += 2;
            return;
        }

        graveyard.Add(card);
    }

    // ---- Phase 6 -------------------------------------------------------------------------------

    private void OpponentCycle()
    {
        var kind = options.Disruption.Sample(disruptionRng);
        if (kind is null)
        {
            return;
        }

        var score = kind switch
        {
            DisruptionKind.GraveyardHate => GraveyardHate(),
            DisruptionKind.Wipe => Wipe(),
            _ => Threat(),
        };
        checks++;
        resilienceSumMilli += score;
        Log($"Opponents: {kind} (resilience {score / 1000.0})");
    }

    private int GraveyardHate()
    {
        exile.AddRange(graveyard);
        graveyard.Clear();
        var lands = battlefield.Count(c => c.IsLand);
        return hand.Exists(c => !c.IsLand && c.ManaValue <= lands) ? 1_000 : 0;
    }

    private int Wipe()
    {
        if (battlefield.Exists(c => c.Has(Tag.Protection)) || TrySpendFromHand(Tag.Protection))
        {
            return 1_000;
        }

        var payoffs = Payoffs();
        while (fodderTokens > 0)
        {
            DieToken(cause: null, payoffs);
        }

        foreach (var creature in battlefield.Where(c => c.IsCreature).ToList())
        {
            Die(creature, cause: null, payoffs);
        }

        return RecoveryNextTurn() ? 500 : 0;
    }

    private bool RecoveryNextTurn()
    {
        var nextMana = ManaSources() + (hand.Exists(c => c.IsLand) ? 1 : 0) + treasureTokens;
        var recast = commandZone.Contains(Commander) && nextMana >= Commander.ManaValue + commanderTax;
        var reanimate = graveyard.Exists(c => c.IsCreature)
            && hand.Exists(c => c.Has(Tag.Reanimate) && c.ManaValue <= nextMana);
        return recast || reanimate;
    }

    private int Threat()
    {
        if (battlefield.Exists(c => c.Has(Tag.Removal)) || TrySpendFromHand(Tag.Removal))
        {
            return 1_000;
        }

        return 0;
    }

    /// <summary>Casts a held instant-speed answer with the mana left open after Phase 5 (INV-4).</summary>
    private bool TrySpendFromHand(Tag tag)
    {
        var answer = hand
            .Where(c => c.Has(tag) && c.Type == CardType.Instant && c.ManaValue <= mana + treasureTokens)
            .OrderBy(c => c.ManaValue)
            .ThenBy(c => c.Id)
            .FirstOrDefault();
        if (answer is null)
        {
            return false;
        }

        Pay(answer.ManaValue);
        hand.Remove(answer);
        graveyard.Add(answer);
        Log($"Respond with {answer}");
        return true;
    }

    // ---- Scoring -------------------------------------------------------------------------------

    /// <summary>
    /// S_syn increment for one event that triggered m active permanents: mean μ_strat × m^(1 + α).
    /// </summary>
    private void ScoreEvent(List<Card> triggered)
    {
        if (triggered.Count == 0)
        {
            return;
        }

        var m = triggered.Count;
        var meanWeight = triggered.Average(c => c.StrategicWeight);
        synergy += meanWeight * Math.Pow(m, 1.0 + options.ChainAlpha);
    }

    private void ScoreDeadDraws()
    {
        var ceiling = ManaSources() + treasureTokens;
        if (hand.Exists(c => !c.IsLand && c.ManaValue > ceiling))
        {
            deadDrawTurns++;
            synergy -= options.DeadDrawPenalty;
        }
    }

    private TrialResult Score(ImmutableArray<int> history)
    {
        var lethal = Scoring.LethalTenths;
        var ttk = Scoring.TurnToKill(history, lethal);
        var final = Math.Min(history[^1], 1_000_000);
        var close = Scoring.CloseoutMilli(ttk, final, lethal, options.MaxTurns);
        var rawMilli = (long)Math.Round(Math.Clamp(synergy, -1_000_000.0, 1_000_000.0) * 1000.0, MidpointRounding.ToEven);
        var syn = Scoring.SynergyMilli(rawMilli);
        var resilience = Scoring.ResilienceMilli(resilienceSumMilli, checks);
        var fitness = Scoring.FitnessMilli(syn, close, resilience);
        return new TrialResult(
            ttk, history, combatTenths, drainTenths, synergy, deadDrawTurns, checks, resilienceSumMilli,
            mulligans, commanderCasts, terraReanimations, syn, close, resilience, fitness);
    }

    // ---- Helpers and checks --------------------------------------------------------------------

    private Card PopTop()
    {
        var card = library[0];
        library.RemoveAt(0);
        return card;
    }

    private void Shuffle(List<Card> cards)
    {
        for (var i = cards.Count - 1; i > 0; i--)
        {
            var j = shuffleRng.Next(i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
    }

    private void Log(FormattableString message) => trace?.Invoke(message.ToString(CultureInfo.InvariantCulture));

    /// <summary>VC-1, VC-2 and INV-3 at every phase boundary.</summary>
    private void Check(string phase)
    {
        if (!options.CheckInvariants)
        {
            return;
        }

        List<Card>[] zones = [library, hand, battlefield, graveyard, exile, commandZone];
        var total = zones.Sum(z => z.Count);
        if (total != Deck.Size)
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"VC-1 at {phase}, turn {turn}: zones hold {total} cards, not {Deck.Size}."));
        }

        var duplicate = zones.SelectMany(z => z).GroupBy(c => c.Id).FirstOrDefault(g => g.Skip(1).Any());
        if (duplicate is not null)
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"VC-1 at {phase}, turn {turn}: {duplicate.First()} is in two zones."));
        }

        if (graveyard.Contains(Commander) || exile.Contains(Commander))
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"VC-2 at {phase}, turn {turn}: the commander left the command zone rules."));
        }

        if (mana < 0 || treasureTokens < 0 || fodderTokens < 0 || landsPlayedThisTurn > 1)
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"INV-3 at {phase}, turn {turn}: a resource went negative or two lands were played."));
        }

        if (zones[CommandZoneIndex].Count > 1)
        {
            throw new InvariantViolationException(string.Create(CultureInfo.InvariantCulture, $"INV-2 at {phase}, turn {turn}: the command zone holds more than the commander."));
        }
    }

    private bool HasteActive() =>
        battlefield.Exists(c => c.Has(Tag.HasteEnabler))
        || graveyard.Exists(c => c.IsCreature && c.Has(Tag.HasteEnabler));

    /// <summary>What is on the board that a new card could connect to.</summary>
    private sealed record BoardEdges(int Outlets, int Payoffs, int Bodies, bool TerraActive, int Reanimators, int GraveCreatures)
    {
        public int TerraBonus(Card card) => TerraActive && card.IsTerraLegal ? 1 : 0;
    }
}
