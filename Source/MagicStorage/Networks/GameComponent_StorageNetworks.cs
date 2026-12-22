using System.Collections.Generic;
using Verse;

namespace MagicStorage
{
    internal interface IStorageConnector
    {
        string Channel { get; }
    }

    // Topology is derived from spawned nodes. Keep independent maps in separate
    // rebuild and reservation scopes so a split cannot invalidate unrelated jobs.
    public sealed class GameComponent_StorageNetworks : GameComponent
    {
        private sealed class Scope
        {
            internal readonly HashSet<CompStorageNode> Links = new HashSet<CompStorageNode>();
            internal readonly HashSet<StorageNetwork> Networks = new HashSet<StorageNetwork>();
            internal readonly StorageOutgoingReservations Reservations = new StorageOutgoingReservations();
            internal readonly HashSet<StorageOutgoingReservations> RemoteLedgers = new HashSet<StorageOutgoingReservations>();
            internal StorageRefreshTimer Maintenance;
            internal bool Dirty = true;
            internal bool Changed;
        }

        private readonly Dictionary<MapComponent_StorageNetworks, Scope> scopes =
            new Dictionary<MapComponent_StorageNetworks, Scope>();

        private readonly Dictionary<string, HashSet<CompStorageNode>> channels =
            new Dictionary<string, HashSet<CompStorageNode>>(System.StringComparer.Ordinal);

        public GameComponent_StorageNetworks(Game game) { }

        private Scope GetScope(MapComponent_StorageNetworks local)
        {
            if (!scopes.TryGetValue(local, out var scope)) scopes.Add(local, scope = new Scope());
            return scope;
        }

        internal IReadOnlyCollection<StorageNetwork> NetworksFor(MapComponent_StorageNetworks local) =>
            GetScope(local).Networks;

        private static string Channel(CompStorageNode node) => (node.parent as IStorageConnector)?.Channel;

        internal List<string> ChannelNames(Thing requester)
        {
            var names = new List<string>();
            foreach (var pair in channels)
                foreach (var node in pair.Value)
                    if (node.parent.Faction == requester.Faction)
                    {
                        names.Add(pair.Key);
                        break;
                    }
            names.Sort(System.StringComparer.Ordinal);
            return names;
        }

        internal int PeerCount(Thing requester, string name)
        {
            int count = 0;
            if (!string.IsNullOrEmpty(name) && channels.TryGetValue(name, out var peers))
                foreach (var peer in peers)
                    if (peer.parent != requester && peer.parent.Faction == requester.Faction) count++;
            return count;
        }

        private void Unlink(Scope scope, CompStorageNode node, string name)
        {
            if (!scope.Links.Remove(node) || !channels.TryGetValue(name, out var peers)) return;
            peers.Remove(node);
            if (peers.Count == 0) channels.Remove(name);
        }

        internal void ChangeChannel(MapComponent_StorageNetworks local, CompStorageNode node, string previous)
        {
            var scope = GetScope(local);
            if (!string.IsNullOrEmpty(previous)) Unlink(scope, node, previous);
            string name = Channel(node);
            if (!string.IsNullOrEmpty(name))
            {
                if (!channels.TryGetValue(name, out var peers))
                    channels.Add(name, peers = new HashSet<CompStorageNode>());
                peers.Add(node);
                scope.Links.Add(node);
            }
            MarkDirty(local);
        }

        internal void Unregister(MapComponent_StorageNetworks local, CompStorageNode node)
        {
            if (scopes.TryGetValue(local, out var scope) && scope.Links.Contains(node))
                Unlink(scope, node, Channel(node));
        }

        internal void NotifyNodeUnavailable(MapComponent_StorageNetworks local, Thing node)
        {
            // A remote unit or endpoint can have claims in the core map's ledger.
            if (!scopes.TryGetValue(local, out var scope)) return;
            scope.Reservations.NotifyNodeUnavailable(node);
            foreach (var ledger in scope.RemoteLedgers) ledger.NotifyNodeUnavailable(node);
        }

        internal void RemoveMap(MapComponent_StorageNetworks local)
        {
            if (!scopes.TryGetValue(local, out var scope)) return;
            MarkDirty(local);
            foreach (var node in local.Nodes)
            {
                Unregister(local, node);
                NotifyNodeUnavailable(local, node.parent);
                node.Network = null;
            }
            scope.Networks.Clear();
            scopes.Remove(local);
            scope.Reservations.DispatchNotifications();
        }

        // Traverse both the old components and the current links. After a rename
        // or split the former peers need a rebuild even if no edge remains.
        private HashSet<MapComponent_StorageNetworks> Affected(MapComponent_StorageNetworks start)
        {
            var result = new HashSet<MapComponent_StorageNetworks> { start };
            var pending = new Queue<MapComponent_StorageNetworks>();
            var seenNetworks = new HashSet<StorageNetwork>();
            var seenLinks = new HashSet<CompStorageNode>();
            pending.Enqueue(start);
            void Include(Map map)
            {
                var other = map.GetComponent<MapComponent_StorageNetworks>();
                if (other != null && scopes.ContainsKey(other) && result.Add(other)) pending.Enqueue(other);
            }
            while (pending.Count > 0)
            {
                var local = pending.Dequeue();
                var scope = scopes[local];
                foreach (var network in scope.Networks)
                {
                    if (!seenNetworks.Add(network)) continue;
                    foreach (var map in network.Maps)
                        if (map != local.map) Include(map);
                }
                foreach (var link in scope.Links)
                {
                    if (!seenLinks.Add(link)) continue;
                    foreach (var peer in channels[Channel(link)])
                    {
                        if (peer.parent.Faction != link.parent.Faction) continue;
                        seenLinks.Add(peer);
                        if (peer.parent.Map != null && peer.parent.Map != local.map) Include(peer.parent.Map);
                    }
                }
            }
            return result;
        }

        internal void MarkDirty(MapComponent_StorageNetworks local)
        {
            GetScope(local);
            foreach (var affected in Affected(local))
            {
                var scope = scopes[affected];
                if (scope.Dirty) continue;
                scope.Dirty = true;
                foreach (var network in scope.Networks) network.Invalidate();
            }
        }

        internal void ConnectIncrementally(MapComponent_StorageNetworks local, CompStorageNode node)
        {
            var scope = GetScope(local);
            if (!string.IsNullOrEmpty(Channel(node)))
            {
                ChangeChannel(local, node, null);
                return;
            }
            if (scope.Dirty) return;
            // A local merge must never leave another map indexing the absorbed graph.
            if (scope.Links.Count != 0) { MarkDirty(local); return; }
            var adjacent = local.AdjacentNetworks(node);
            StorageNetwork target = null;
            foreach (var network in adjacent)
                if (target == null || network.NodeCount > target.NodeCount) target = network;
            if (target == null)
            {
                target = new StorageNetwork(scope.Reservations);
                scope.Networks.Add(target);
            }
            target.AddNode(node);
            foreach (var network in adjacent)
                if (network != target)
                {
                    target.Absorb(network);
                    scope.Networks.Remove(network);
                }
            target.FinishRebuild();
            scope.Changed = true;
        }

        internal void TickMap(MapComponent_StorageNetworks local, int tick)
        {
            var scope = GetScope(local);
            EnsureCurrent(local, scope);
            if (scope.Maintenance.IsDue(StorageRefreshTask.NetworkMaintenance, tick)) scope.Reservations.Validate();
            scope.Reservations.DispatchNotifications();
        }

        internal void EnsureCurrent(MapComponent_StorageNetworks local) => EnsureCurrent(local, GetScope(local));

        private void EnsureCurrent(MapComponent_StorageNetworks local, Scope scope)
        {
            if (scope.Dirty) Rebuild(local);
            else if (!scope.Changed) return;
            scope.Changed = false;
            local.NotifyReceiverSettingsChanged();
            scope.Reservations.Validate();
            local.NotifyNetworkClients();
        }

        private void Rebuild(MapComponent_StorageNetworks start)
        {
            var affected = Affected(start);
            foreach (var local in affected)
            {
                var scope = scopes[local];
                foreach (var old in scope.Networks) old.Invalidate();
                scope.Networks.Clear();
                scope.RemoteLedgers.Clear();
                scope.Dirty = false;
                scope.Changed = true;
            }
            var visited = new HashSet<CompStorageNode>();
            var queue = new Queue<CompStorageNode>();
            var component = new List<CompStorageNode>();
            var expanded = new HashSet<string>();
            foreach (var local in affected)
            foreach (var root in local.Nodes)
            {
                if (!visited.Add(root)) continue;
                component.Clear();
                expanded.Clear();
                var owner = local;
                queue.Enqueue(root);
                while (queue.Count > 0)
                {
                    var node = queue.Dequeue();
                    component.Add(node);
                    var site = node.parent.Map.GetComponent<MapComponent_StorageNetworks>();
                    if (node.parent is Building_StorageCore) owner = site;
                    site.EnqueueNeighbours(node, visited, queue);
                    var name = Channel(node);
                    if (string.IsNullOrEmpty(name) || !expanded.Add(name)) continue;
                    foreach (var peer in channels[name])
                        if (peer.parent.Faction == node.parent.Faction && visited.Add(peer)) queue.Enqueue(peer);
                }
                // Keep the ledger stable when a link changes the BFS root.
                var network = new StorageNetwork(scopes[owner].Reservations);
                foreach (var node in component) network.AddNode(node);
                network.FinishRebuild();
                foreach (var map in network.Maps)
                {
                    var site = scopes[map.GetComponent<MapComponent_StorageNetworks>()];
                    site.Networks.Add(network);
                    if (network.CanWork && map != owner.map) site.RemoteLedgers.Add(scopes[owner].Reservations);
                }
            }
            foreach (var local in affected)
                if (local != start) scopes[local].Reservations.ValidateTopology();
        }
    }
}
