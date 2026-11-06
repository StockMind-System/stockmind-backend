namespace StockMind.SharedKernel.Exceptions;

public sealed class ConflictException(string message) : Exception(message);
