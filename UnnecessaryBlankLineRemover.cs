#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Madoka.CSharpCodeAssister
{
    internal static class UnnecessaryBlankLineRemover
    {
        public static string? TryRemove(string text, int caretPosition)
        {
            if (string.IsNullOrEmpty(text) || caretPosition < 0 || caretPosition > text.Length)
                return null;

            var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
            var typeDeclaration = TryFindEnclosingType(root, caretPosition);
            if (typeDeclaration is null)
                return null;

            if (typeDeclaration.OpenBraceToken.IsMissing || typeDeclaration.CloseBraceToken.IsMissing)
                return null;

            var sourceText = SourceText.From(text);
            var lines = sourceText.Lines;
            var openBraceLine = lines.GetLineFromPosition(typeDeclaration.OpenBraceToken.SpanStart).LineNumber;
            var closeBraceLine = lines.GetLineFromPosition(typeDeclaration.CloseBraceToken.SpanStart).LineNumber;
            if (closeBraceLine <= openBraceLine)
                return null;

            var protectedLines = CollectTokenLines(typeDeclaration, lines);
            var memberRanges = CollectMemberRanges(sourceText, typeDeclaration);
            var removeLines = new SortedSet<int>();

            if (memberRanges.Count == 0)
            {
                for (var lineNumber = openBraceLine + 1; lineNumber < closeBraceLine; lineNumber++)
                    TryAddBlankLine(sourceText, lines[lineNumber], protectedLines, removeLines);

                return ApplyRemovals(sourceText, removeLines);
            }

            for (var lineNumber = openBraceLine + 1; lineNumber < memberRanges[0].HeaderStartLine; lineNumber++)
                TryAddBlankLine(sourceText, lines[lineNumber], protectedLines, removeLines);

            foreach (var range in memberRanges)
            {
                for (var lineNumber = range.HeaderStartLine; lineNumber <= range.DeclarationLine; lineNumber++)
                    TryAddBlankLine(sourceText, lines[lineNumber], protectedLines, removeLines);
            }

            for (var index = 0; index < memberRanges.Count - 1; index++)
            {
                CollapseGap(
                    sourceText,
                    memberRanges[index].EndLine + 1,
                    memberRanges[index + 1].HeaderStartLine - 1,
                    removeLines);
            }

            for (var lineNumber = memberRanges[memberRanges.Count - 1].EndLine + 1; lineNumber < closeBraceLine; lineNumber++)
                TryAddBlankLine(sourceText, lines[lineNumber], protectedLines, removeLines);

            return ApplyRemovals(sourceText, removeLines);
        }

        private static TypeDeclarationSyntax? TryFindEnclosingType(CompilationUnitSyntax root, int caretPosition)
        {
            var token = root.FindToken(caretPosition);
            if (token.RawKind == (int)SyntaxKind.None)
            {
                token = root.FindToken(Math.Max(0, caretPosition - 1));
                if (token.RawKind == (int)SyntaxKind.None)
                    return null;
            }

            return token.Parent?
                .AncestorsAndSelf()
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault();
        }

        private static List<MemberLineRange> CollectMemberRanges(
            SourceText sourceText,
            TypeDeclarationSyntax typeDeclaration)
        {
            var lines = sourceText.Lines;
            var ranges = new List<MemberLineRange>();

            foreach (var member in typeDeclaration.Members)
            {
                if (member.Span.IsEmpty)
                    continue;

                var headerStartLine = GetHeaderStartLine(sourceText, member);
                var declarationLine = GetDeclarationLine(sourceText, member);
                var endLine = lines.GetLineFromPosition(member.Span.End - 1).LineNumber;

                if (declarationLine < headerStartLine)
                    declarationLine = headerStartLine;
                if (endLine < declarationLine)
                    endLine = declarationLine;

                ranges.Add(new MemberLineRange(headerStartLine, declarationLine, endLine));
            }

            return ranges;
        }

        private static int GetHeaderStartLine(SourceText sourceText, MemberDeclarationSyntax member)
        {
            var lines = sourceText.Lines;
            var firstToken = member.GetFirstToken();

            foreach (var trivia in firstToken.LeadingTrivia)
            {
                if (IsCommentTrivia(trivia))
                    return lines.GetLineFromPosition(trivia.SpanStart).LineNumber;
            }

            return lines.GetLineFromPosition(member.SpanStart).LineNumber;
        }

        private static bool IsCommentTrivia(SyntaxTrivia trivia)
        {
            return trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);
        }

        private static int GetDeclarationLine(SourceText sourceText, MemberDeclarationSyntax member)
        {
            var lines = sourceText.Lines;
            var position = member.SpanStart;

            if (member.AttributeLists.Count > 0)
            {
                var lastAttributeList = member.AttributeLists[member.AttributeLists.Count - 1];
                var attributeListEnd = lastAttributeList.Span.End;
                foreach (var token in member.DescendantTokens())
                {
                    if (token.SpanStart >= attributeListEnd)
                    {
                        position = token.SpanStart;
                        break;
                    }
                }
            }

            return lines.GetLineFromPosition(position).LineNumber;
        }

        private static HashSet<int> CollectTokenLines(TypeDeclarationSyntax typeDeclaration, TextLineCollection lines)
        {
            var tokenLines = new HashSet<int>();
            foreach (var token in typeDeclaration.DescendantTokens())
            {
                if (token.Span.IsEmpty)
                    continue;

                var startLine = lines.GetLineFromPosition(token.SpanStart).LineNumber;
                var endLine = lines.GetLineFromPosition(token.Span.End - 1).LineNumber;
                for (var lineNumber = startLine; lineNumber <= endLine; lineNumber++)
                    tokenLines.Add(lineNumber);
            }

            return tokenLines;
        }

        private static void TryAddBlankLine(
            SourceText sourceText,
            TextLine line,
            HashSet<int> protectedLines,
            ISet<int> removeLines)
        {
            if (protectedLines.Contains(line.LineNumber))
                return;

            if (IsBlankLine(sourceText, line))
                removeLines.Add(line.LineNumber);
        }

        private static bool IsBlankLine(SourceText sourceText, TextLine line)
        {
            for (var index = line.Start; index < line.End; index++)
            {
                if (!char.IsWhiteSpace(sourceText[index]))
                    return false;
            }

            return true;
        }

        private static void CollapseGap(
            SourceText sourceText,
            int gapStartLine,
            int gapEndLine,
            ISet<int> removeLines)
        {
            if (gapStartLine > gapEndLine)
                return;

            var lines = sourceText.Lines;
            for (var lineNumber = gapStartLine; lineNumber <= gapEndLine; lineNumber++)
            {
                if (!IsBlankLine(sourceText, lines[lineNumber]))
                    return;
            }

            for (var lineNumber = gapStartLine + 1; lineNumber <= gapEndLine; lineNumber++)
                removeLines.Add(lineNumber);
        }

        private static string? ApplyRemovals(SourceText sourceText, IReadOnlyCollection<int> removeLines)
        {
            if (removeLines.Count == 0)
                return null;

            var changes = new List<TextChange>(removeLines.Count);
            foreach (var lineNumber in removeLines)
            {
                changes.Add(new TextChange(
                    sourceText.Lines[lineNumber].SpanIncludingLineBreak,
                    string.Empty));
            }

            changes.Sort((left, right) => right.Span.Start.CompareTo(left.Span.Start));

            var result = sourceText;
            foreach (var change in changes)
                result = result.WithChanges(change);

            return result.ToString();
        }

        private readonly struct MemberLineRange
        {
            public MemberLineRange(int headerStartLine, int declarationLine, int endLine)
            {
                HeaderStartLine = headerStartLine;
                DeclarationLine = declarationLine;
                EndLine = endLine;
            }

            public int HeaderStartLine { get; }
            public int DeclarationLine { get; }
            public int EndLine { get; }
        }
    }
}
