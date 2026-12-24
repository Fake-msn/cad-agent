// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/dim_audit.rs @ e0c34b0（[f64; 2] 语义）
namespace CadAgent.Core.Cad.Scene;

/// <summary>二维点/向量（对应上游 [f64; 2]）。</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
}
