using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.DeliveryFlow;

internal sealed class DeliveryYard
{
    internal const string GraphId = "graybox-eight";
    internal readonly IReadOnlyList<RouteNode> Nodes = Array.AsReadOnly(new[]
    {
        Node("S",0,"warehouse",0,0), Node("A",1,"outer_farm",-32,-40,"ufo"),
        Node("B",1,"canyon",0,-40,"tornado"), Node("C",1,"highway",32,-40,"cow_rider"),
        Node("D",2,"farm_delivery",-32,-80,"ufo"), Node("E",2,"fuel",0,-80),
        Node("F",2,"city_delivery",32,-80,"cow_rider"), Node("T",3,"receiver",0,-120)
    });
    internal readonly IReadOnlyList<RouteEdge> Edges;
    internal Vector3 Receiver => At("T") + new Vector3(8, 0, 0);
    internal StaticBody3D Pad { get; private set; } = null!;
    private static RouteNode Node(string id, int layer, string kind, int x, int z, params string[] risks)
        => new(id, layer, kind, new(x, 0, z), id == "E" ? "E-pump" : null, Array.AsReadOnly(risks));
    internal Vector3 At(string id) => Nodes.Single(n => n.NodeId == id).PositionM;
    internal DeliveryYard()
    {
        RouteEdge Edge(string from, string to, int seconds)
        {
            string id = from + "-" + to;
            return new(id, from, to, seconds, seconds * .02m, Nodes.Single(n => n.NodeId == to).DisclosedRisks, id);
        }
        Edges = Array.AsReadOnly(new[] { Edge("S","A",180),Edge("S","B",120),Edge("S","C",180),
            Edge("A","D",180),Edge("A","E",180),Edge("B","D",180),Edge("B","F",120),
            Edge("C","E",120),Edge("C","F",180),Edge("D","T",180),Edge("E","T",180),Edge("F","T",180) });
    }
    internal void Build(Node3D parent)
    {
        StaticBody3D Box(string name, Vector3 position, Vector3 size, Color color)
        {
            var body = new StaticBody3D { Name = name, Position = position };
            body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
            body.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = size },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = color }
            });
            parent.AddChild(body);
            return body;
        }
        Box("Terrain", new(0, -.22f, -60), new(120, .2f, 164), Colors.DarkOliveGreen);
        foreach (var edge in Edges)
        {
            var start = At(edge.FromNodeId);
            var end = At(edge.ToNodeId);
            var road = Box(edge.EdgeId, (start + end) / 2 + Vector3.Down * .12f,
                new(6, .2f, start.DistanceTo(end)), Colors.DarkSlateGray);
            road.LookAt(end + Vector3.Down * .12f);
        }
        foreach (var node in Nodes)
            Box("Bay" + node.NodeId, node.PositionM + Vector3.Down * .1f,
                node.Layer is 1 or 2 ? new(30, .2f, 32) : new(14, .2f, 16), Colors.Gray);
        Pad = Box("ReceivingPad", Receiver + Vector3.Down * .08f, new(6, .2f, 8), Colors.DarkSeaGreen);
        foreach (var id in new[] { "S", "E", "T" })
            Box("Building" + id, At(id) + new Vector3(id == "S" ? -10 : -20, 2, 0), new(5, 4, 8), Colors.SteelBlue);
        Box("OrderBoard", At("S") + new Vector3(-3, 1, -3), new(.2f, 2, 1), Colors.Tan);
    }
}
