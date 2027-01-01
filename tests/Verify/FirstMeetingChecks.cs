using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckFirstMeetings()
    {
        var start = new MapPoint(0, 0) { PointType = MapPointType.Ancient };
        var boss = new MapPoint(0, 16) { PointType = MapPointType.Boss };
        var map = new MockCraftedActMap(2, 16, start, boss);
        MapPoint Add(int col, int row, params MapPoint[] parents)
        {
            map.Put(col, row, MapPointType.RestSite);
            var point = map.GetPoint(col, row)!;
            foreach (var parent in parents) parent.AddChildPoint(point);
            return point;
        }

        // P must pass A, Q bypasses A via X. Both branches can choose B or Y after rejoining.
        var first = Add(0, 1, start);
        map.startMapPoints.Add(first);
        var second = Add(0, 2, first);
        var fork = Add(0, 3, second);
        var p = Add(0, 4, fork);
        var q = Add(1, 4, fork);
        var a = Add(0, 5, p);
        var x = Add(1, 5, q);
        var left = a;
        var right = x;
        for (int row = 6; row <= 9; row++)
        {
            left = Add(0, row, left);
            right = Add(1, row, right);
        }
        var join = Add(0, 10, left, right);
        var b = Add(0, 11, join);
        var y = Add(1, 11, join);
        var tail = Add(0, 12, b, y);
        for (int row = 13; row <= 15; row++) tail = Add(0, row, tail);
        tail.AddChildPoint(boss);
        a.PointType = MapPointType.Unknown;
        b.PointType = MapPointType.Monster;

        MapCoord[] stops = [a.coord, b.coord];
        var run = CreateRun("1");
        run.Map = map;
        Check(RoutePlanner.TargetCount(Journey.PlanSeed(run)) == 2 &&
            CheckMap(run, Journey.PlanSeed(run), "Mixed pair").Stops.SequenceEqual(stops),
            "Expected a question-mark stop and a monster stop.");
        void ExpectDisplay(MapPoint current, params MapCoord[] expected)
        {
            Check(Journey.GetDisplay() is { Met: null } display && display.Current == current.coord &&
                display.Stops.SequenceEqual(stops) && display.Reachable.SetEquals(expected),
                $"Incorrect first meetings at {current.coord}, expected [{string.Join(", ", expected)}].");
        }

        foreach (var node in new[] { start, first, second, fork }) run.AddVisitedMapCoord(node.coord);
        ExpectDisplay(fork, stops);
        run.AddVisitedMapCoord(p.coord);
        Check(RoutePlanner.Reachable(map, p.coord, stops).SetEquals(stops), "P should lead to both rooms.");
        ExpectDisplay(p, a.coord);
        Check(RoutePlanner.FirstMeetings(map, p.coord, stops, 1).SetEquals(stops),
            "One flight should let P bypass A and meet at B.");
        run.AddVisitedMapCoord(a.coord);
        Check(Journey.GetDisplay() is { Reachable.Count: 0 } met && met.Met == a.coord &&
            met.Stops.SequenceEqual([a.coord]), "Meeting at A did not retire B.");

        run.ClearVisitedMapCoordsDebug();
        foreach (var node in new[] { start, first, second, fork, q }) run.AddVisitedMapCoord(node.coord);
        ExpectDisplay(q, b.coord);
        var boots = (WingedBoots)ModelDb.Relic<WingedBoots>().ToMutable();
        run.Players[0].AddRelicInternal(boots, -1, true);
        int charges = boots.DisplayAmount;
        foreach (int remaining in new[] { charges, 1, 0 })
        {
            boots.TimesUsed = charges - remaining;
            Check(MapTravel.GetTravelablePointsFrom(run, q).Contains(a) == (remaining > 0),
                $"Unexpected game travel permission with {remaining} flights.");
            ExpectDisplay(q, remaining > 0 ? stops : [b.coord]);
            var crossings = Journey.GetDisplay()!.RequiresCrossing;
            Check(remaining > 0 ? crossings?.SetEquals([a.coord]) == true : crossings is null or { Count: 0 },
                "Only the early stop should require a crossing from Q while boots are available.");
        }

        Check(RoutePlanner.FirstMeetings(map, q.coord, stops).SetEquals([b.coord]),
            "Q could cross to A without a flight.");
        Check(RoutePlanner.FirstMeetings(map, q.coord, stops, 0, [a]).SetEquals([a.coord]),
            "An extra first step granted by the game was ignored.");
        Check(RoutePlanner.FirstMeetings(map, q.coord, stops, 1, [x]).SetEquals([b.coord]),
            "Flights overrode a restricted first step.");
        Check(RoutePlanner.FirstMeetings(map, q.coord, stops, 1, []).Count == 0,
            "An empty travel list allowed movement.");

        // Artificial targets to stress the flight budget, independent of the stop picker.
        // Move the second target before the join. From P, reaching it first requires
        // flying to X and then flying back left. Walking Q -> X saves the second flight.
        MapCoord[] beforeJoin = [a.coord, left.coord];
        Check(RoutePlanner.FirstMeetings(map, p.coord, beforeJoin, 1, [a, x]).SetEquals([a.coord]),
            "One flight was spent twice.");
        Check(RoutePlanner.FirstMeetings(map, fork.coord, beforeJoin, 1, [p]).SetEquals([a.coord]),
            "A later crossing did not consume a flight.");
        Check(RoutePlanner.FirstMeetings(map, p.coord, beforeJoin, 2).SetEquals(beforeJoin),
            "Two flights should permit crossing out and back.");
        foreach (var order in new[] { new[] { p, q }, new[] { q, p } })
            Check(RoutePlanner.FirstMeetings(map, fork.coord, beforeJoin, 1, order).SetEquals(beforeJoin),
                "Reaching X with no flights left masked a path that saved a flight.");

        // Remove eligible rooms one at a time. A new run avoids reusing the cached itinerary.
        b.PointType = MapPointType.Elite;
        run = CreateRun("single");
        run.Map = map;
        Check(CheckMap(run, Journey.PlanSeed(run), "Single stop").Stops.SequenceEqual([a.coord]),
            "A single avoidable stop was lost.");
        a.PointType = MapPointType.Shop;
        run = CreateRun("empty");
        run.Map = map;
        Check(CheckMap(run, Journey.PlanSeed(run), "No stops").Stops.Length == 0, "Unexpected fallback stop.");
        CheckThreeMeetings();
    }

    private static void CheckThreeMeetings()
    {
        // A single lane forks at each eligible room and immediately rejoins.
        // The mandatory question mark on row 7 can never be a stop.
        var start = new MapPoint(0, 0) { PointType = MapPointType.Ancient };
        var boss = new MapPoint(0, 16) { PointType = MapPointType.Boss };
        var map = new MockCraftedActMap(2, 16, start, boss);
        int[] rows = [5, 8, 11];
        MapPoint[] prior = [start];
        for (int row = 1; row <= 15; ++row)
        {
            bool fork = rows.Contains(row);
            var type = row switch
            {
                5 or 7 or 11 => MapPointType.Unknown,
                8 => MapPointType.Monster,
                _ => MapPointType.RestSite
            };
            map.Put(0, row, type);
            if (fork) map.Put(1, row, MapPointType.Elite);
            var points = map.GetPointsInRow(row).ToArray();
            foreach (var parent in prior)
            foreach (var point in points)
                parent.AddChildPoint(point);
            prior = points;
        }
        map.startMapPoints.Add(map.GetPoint(0, 1)!);
        prior.Single().AddChildPoint(boss);
        var stops = rows.Select(row => map.GetPoint(0, row)!.coord).ToArray();

        foreach (var (seed, target) in new[] { ("7", 1), ("1", 2), ("4", 3) })
        {
            var run = CreateRun(seed);
            run.Map = map;
            var key = Journey.PlanSeed(run);
            var actual = CheckMap(run, key, $"Target {target}").Stops;
            Check(RoutePlanner.TargetCount(key) == target && actual.Length == target && actual.All(stops.Contains),
                $"Failed to select the requested {target} stops on a map allowing all counts.");
            if (target != 3) continue;

            for (int skip = 0; skip <= stops.Length; ++skip)
            {
                run.ClearVisitedMapCoordsDebug();
                run.AddVisitedMapCoord(start.coord);
                for (int row = 1; row <= 12; ++row)
                {
                    int index = Array.IndexOf(rows, row);
                    var next = map.GetPoint(index >= 0 && index < skip ? 1 : 0, row)!;
                    Check(run.CurrentMapPoint!.Children.Contains(next), $"Invalid bypass at row {row}.");
                    run.AddVisitedMapCoord(next.coord);
                    var display = Journey.GetDisplay();
                    bool firstHit = skip < stops.Length && row == rows[skip];
                    Check(Journey.ResolveEntry(next.PointType, null) == (firstHit ? MapPointType.Shop : next.PointType),
                        $"Incorrect room replacement at row {row} after skipping {skip} stops.");
                    if (skip < stops.Length && row >= rows[skip])
                        Check(display is { Reachable.Count: 0 } && display.Met == stops[skip] &&
                            display.Stops.SequenceEqual([stops[skip]]), $"Stop {skip + 1} failed to retire later stops.");
                    else if (row <= rows[^1])
                        Check(display is { Met: null } && display.Reachable.SetEquals(stops.Where(c => c.row > row)),
                            $"Wrong remaining meetings after bypass at row {row}.");
                    else Check(display == null, "Merchant remained after bypassing all three stops.");
                }
            }
        }

        // Reserve the entire row even on a mixed map where the other lane
        // still contains a perfectly reachable monster.
        map.GetPoint(1, 8)!.PointType = MapPointType.Treasure;
        var fallback = CreateRun("4");
        fallback.Map = map;
        Check(CheckMap(fallback, Journey.PlanSeed(fallback), "Triple fallback").Stops.SequenceEqual([stops[0], stops[2]]),
            "The merchant selected a stop on the treasure row.");
        Check(!RoutePlanner.ProtectedRoom(map.GetPoint(0, 14)!) &&
            RoutePlanner.ProtectedRoom(map.GetPoint(0, 15)!) && RoutePlanner.ProtectedRoom(map.GetPoint(1, 8)!),
            "Only chests and pre-boss rest sites should receive the extra clearance.");
        Console.WriteLine("First meetings: targets 1-3, independent bypasses, mixed rooms and fallbacks to 2, 1 and 0");
    }
}
