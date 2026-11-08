namespace KaneCode.Theming;

/// <summary>
/// String constants for all theme-aware resource keys used across the application.
/// </summary>
internal static class ThemeResourceKeys
{
    // Window / chrome
    public const string WindowBackground = nameof(WindowBackground);
    public const string WindowForeground = nameof(WindowForeground);

    // Menu
    public const string MenuBackground = nameof(MenuBackground);
    public const string MenuForeground = nameof(MenuForeground);
    public const string MenuItemHighlight = nameof(MenuItemHighlight);
    public const string MenuPopupBackground = nameof(MenuPopupBackground);
    public const string MenuPopupBorder = nameof(MenuPopupBorder);
    public const string MenuSeparator = nameof(MenuSeparator);
    public const string MenuItemDisabledForeground = nameof(MenuItemDisabledForeground);

    // Buttons
    public const string ButtonMouseOverBackground = nameof(ButtonMouseOverBackground);
    public const string ButtonPressedBackground = nameof(ButtonPressedBackground);
    public const string ButtonPressedForeground = nameof(ButtonPressedForeground);

    // Inputs / common controls
    public const string ControlBackground = nameof(ControlBackground);
    public const string ControlForeground = nameof(ControlForeground);
    public const string ControlBorder = nameof(ControlBorder);
    public const string ControlDisabledForeground = nameof(ControlDisabledForeground);
    public const string ControlHoverBackground = nameof(ControlHoverBackground);
    public const string ControlSelectionBackground = nameof(ControlSelectionBackground);
    public const string ControlSelectionForeground = nameof(ControlSelectionForeground);

    // Status bar
    public const string StatusBarBackground = nameof(StatusBarBackground);
    public const string StatusBarForeground = nameof(StatusBarForeground);

    // Side panels
    public const string PanelBackground = nameof(PanelBackground);
    public const string PanelForeground = nameof(PanelForeground);
    public const string PanelHeaderForeground = nameof(PanelHeaderForeground);
    public const string PanelSecondaryBackground = nameof(PanelSecondaryBackground);

    // Splitter
    public const string SplitterBackground = nameof(SplitterBackground);

    // Tab strip
    public const string TabStripBackground = nameof(TabStripBackground);
    public const string TabForeground = nameof(TabForeground);
    public const string TabSelectedBackground = nameof(TabSelectedBackground);
    public const string TabSelectedForeground = nameof(TabSelectedForeground);
    public const string TabCloseButtonForeground = nameof(TabCloseButtonForeground);
    public const string TabCloseButtonHoverBackground = nameof(TabCloseButtonHoverBackground);

    // Editor
    public const string EditorBackground = nameof(EditorBackground);
    public const string EditorForeground = nameof(EditorForeground);
    public const string EditorLineNumbersForeground = nameof(EditorLineNumbersForeground);
    public const string SyntaxDefaultForeground = nameof(SyntaxDefaultForeground);
    public const string SyntaxKeywordForeground = nameof(SyntaxKeywordForeground);
    public const string SyntaxCommentForeground = nameof(SyntaxCommentForeground);
    public const string SyntaxStringForeground = nameof(SyntaxStringForeground);
    public const string SyntaxNumberForeground = nameof(SyntaxNumberForeground);
    public const string SyntaxPreprocessorForeground = nameof(SyntaxPreprocessorForeground);
    public const string SyntaxTypeForeground = nameof(SyntaxTypeForeground);

    // TreeView
    public const string TreeViewItemSelectedBackground = nameof(TreeViewItemSelectedBackground);
    public const string TreeViewItemSelectedForeground = nameof(TreeViewItemSelectedForeground);
    public const string TreeViewItemMouseOverBackground = nameof(TreeViewItemMouseOverBackground);

    // Explorer panel
    public const string ExplorerExpanderForeground = nameof(ExplorerExpanderForeground);
    public const string ExplorerItemInactiveSelectedBackground = nameof(ExplorerItemInactiveSelectedBackground);
    public const string ExplorerGitBadgeBackground = nameof(ExplorerGitBadgeBackground);
    public const string ExplorerFolderIconForeground = nameof(ExplorerFolderIconForeground);
    public const string ExplorerFileIconForeground = nameof(ExplorerFileIconForeground);
    public const string ExplorerCsFileIconForeground = nameof(ExplorerCsFileIconForeground);
    public const string ExplorerConfigFileIconForeground = nameof(ExplorerConfigFileIconForeground);
    public const string ExplorerMarkdownFileIconForeground = nameof(ExplorerMarkdownFileIconForeground);
    public const string ExplorerProjectIconForeground = nameof(ExplorerProjectIconForeground);
    public const string ExplorerSolutionIconForeground = nameof(ExplorerSolutionIconForeground);
    public const string ExplorerDependenciesIconForeground = nameof(ExplorerDependenciesIconForeground);
    public const string ExplorerFrameworkIconForeground = nameof(ExplorerFrameworkIconForeground);
    public const string ExplorerPackageIconForeground = nameof(ExplorerPackageIconForeground);

    // Roslyn semantic classification
    public const string RoslynTypeForeground = nameof(RoslynTypeForeground);
    public const string RoslynInterfaceForeground = nameof(RoslynInterfaceForeground);
    public const string RoslynEnumForeground = nameof(RoslynEnumForeground);
    public const string RoslynEnumMemberForeground = nameof(RoslynEnumMemberForeground);
    public const string RoslynDelegateForeground = nameof(RoslynDelegateForeground);
    public const string RoslynTypeParameterForeground = nameof(RoslynTypeParameterForeground);
    public const string RoslynMethodForeground = nameof(RoslynMethodForeground);
    public const string RoslynPropertyForeground = nameof(RoslynPropertyForeground);
    public const string RoslynEventForeground = nameof(RoslynEventForeground);
    public const string RoslynFieldForeground = nameof(RoslynFieldForeground);
    public const string RoslynParameterForeground = nameof(RoslynParameterForeground);
    public const string RoslynLocalForeground = nameof(RoslynLocalForeground);
    public const string RoslynNamespaceForeground = nameof(RoslynNamespaceForeground);
    public const string RoslynControlKeywordForeground = nameof(RoslynControlKeywordForeground);
    public const string RoslynStringEscapeForeground = nameof(RoslynStringEscapeForeground);
    public const string RoslynOperatorOverloadForeground = nameof(RoslynOperatorOverloadForeground);
    public const string RoslynLabelForeground = nameof(RoslynLabelForeground);

    // Diagnostics
    public const string DiagnosticErrorForeground = nameof(DiagnosticErrorForeground);
    public const string DiagnosticWarningForeground = nameof(DiagnosticWarningForeground);
    public const string DiagnosticInfoForeground = nameof(DiagnosticInfoForeground);

    // Git status badges
    public const string GitModifiedForeground = nameof(GitModifiedForeground);
    public const string GitAddedForeground = nameof(GitAddedForeground);
    public const string GitUntrackedForeground = nameof(GitUntrackedForeground);
    public const string GitDeletedForeground = nameof(GitDeletedForeground);
    public const string GitConflictForeground = nameof(GitConflictForeground);

    // Completion popup
    public const string CompletionBackground = nameof(CompletionBackground);
    public const string CompletionForeground = nameof(CompletionForeground);
    public const string CompletionSelectedBackground = nameof(CompletionSelectedBackground);
    public const string CompletionSelectedForeground = nameof(CompletionSelectedForeground);
    public const string CompletionBorder = nameof(CompletionBorder);

    // Error list panel
    public const string ErrorListBackground = nameof(ErrorListBackground);
    public const string ErrorListForeground = nameof(ErrorListForeground);
    public const string ErrorListHeaderBackground = nameof(ErrorListHeaderBackground);
    public const string ErrorListHeaderForeground = nameof(ErrorListHeaderForeground);
    public const string ErrorListSelectedBackground = nameof(ErrorListSelectedBackground);
    public const string ErrorListGridLine = nameof(ErrorListGridLine);
    public const string ErrorListFilterActiveBackground = nameof(ErrorListFilterActiveBackground);
    public const string ErrorListFilterInactiveBackground = nameof(ErrorListFilterInactiveBackground);
    public const string ErrorListFixLinkForeground = nameof(ErrorListFixLinkForeground);

    // Quick Info tooltip
    public const string TooltipBackground = nameof(TooltipBackground);
    public const string TooltipForeground = nameof(TooltipForeground);
    public const string TooltipBorder = nameof(TooltipBorder);

    // AI Chat panel
    public const string AiChatBackground = nameof(AiChatBackground);
    public const string AiChatForeground = nameof(AiChatForeground);
    public const string AiChatSecondaryForeground = nameof(AiChatSecondaryForeground);
    public const string AiChatHeaderBackground = nameof(AiChatHeaderBackground);
    public const string AiChatHeaderForeground = nameof(AiChatHeaderForeground);
    public const string AiChatBorder = nameof(AiChatBorder);
    public const string AiChatInputBackground = nameof(AiChatInputBackground);
    public const string AiChatUserBubble = nameof(AiChatUserBubble);
    public const string AiChatUserForeground = nameof(AiChatUserForeground);
    public const string AiChatAssistantBubble = nameof(AiChatAssistantBubble);
    public const string AiChatAssistantForeground = nameof(AiChatAssistantForeground);
    public const string AiChatCodeBlockBackground = nameof(AiChatCodeBlockBackground);
    public const string AiChatCodeForeground = nameof(AiChatCodeForeground);
    public const string AiChatSendButtonBackground = nameof(AiChatSendButtonBackground);
    public const string AiChatSendButtonForeground = nameof(AiChatSendButtonForeground);
    public const string AiChatThinkingBackground = nameof(AiChatThinkingBackground);
    public const string AiChatThinkingForeground = nameof(AiChatThinkingForeground);
    public const string AiChatThinkingBorder = nameof(AiChatThinkingBorder);
    public const string AiChatRefTagBackground = nameof(AiChatRefTagBackground);
    public const string AiChatRefTagForeground = nameof(AiChatRefTagForeground);

    // AI Chat context blocks
    public const string AiChatContextBackground = nameof(AiChatContextBackground);
    public const string AiChatContextContentBackground = nameof(AiChatContextContentBackground);
    public const string AiChatContextBorder = nameof(AiChatContextBorder);
    public const string AiChatContextForeground = nameof(AiChatContextForeground);

    // AI Chat tool-call blocks
    public const string AiChatToolCallBackground = nameof(AiChatToolCallBackground);
    public const string AiChatToolCallContentBackground = nameof(AiChatToolCallContentBackground);
    public const string AiChatToolCallBorder = nameof(AiChatToolCallBorder);
    public const string AiChatToolCallForeground = nameof(AiChatToolCallForeground);
    public const string AiChatToolCallSuccessForeground = nameof(AiChatToolCallSuccessForeground);
    public const string AiChatToolCallErrorForeground = nameof(AiChatToolCallErrorForeground);

    // AI Chat thinking blocks
    public const string AiChatThinkingContentBackground = nameof(AiChatThinkingContentBackground);

    // AI Chat streaming header preview
    public const string AiChatStreamingContentForeground = nameof(AiChatStreamingContentForeground);

    // Inline rename
    public const string RenameHighlightBackground = nameof(RenameHighlightBackground);
    public const string RenameHighlightBorder = nameof(RenameHighlightBorder);
    public const string RenameActiveBackground = nameof(RenameActiveBackground);
    public const string RenameActiveBorder = nameof(RenameActiveBorder);
    public const string RenamePreviewBackground = nameof(RenamePreviewBackground);
    public const string RenamePreviewForeground = nameof(RenamePreviewForeground);
    public const string RenamePreviewBorder = nameof(RenamePreviewBorder);

    // Interaction and custom-renderer roles
    public const string AccentForeground = nameof(AccentForeground);
    public const string ControlPressedForeground = nameof(ControlPressedForeground);
    public const string EditorSelectionBackground = nameof(EditorSelectionBackground);
    public const string EditorSelectionForeground = nameof(EditorSelectionForeground);
    public const string EditorInactiveSelectionBackground = nameof(EditorInactiveSelectionBackground);
    public const string EditorCurrentLineBackground = nameof(EditorCurrentLineBackground);
    public const string EditorCurrentLineBorder = nameof(EditorCurrentLineBorder);
    public const string EditorCaretForeground = nameof(EditorCaretForeground);
    public const string EditorSearchBackground = nameof(EditorSearchBackground);
    public const string EditorSearchBorder = nameof(EditorSearchBorder);
    public const string EditorFoldingBackground = nameof(EditorFoldingBackground);
    public const string EditorFoldingForeground = nameof(EditorFoldingForeground);
    public const string DiffAddedBackground = nameof(DiffAddedBackground);
    public const string DiffDeletedBackground = nameof(DiffDeletedBackground);
    public const string DiffModifiedBackground = nameof(DiffModifiedBackground);
    public const string ErrorListSelectedForeground = nameof(ErrorListSelectedForeground);
    public const string TerminalBackground = nameof(TerminalBackground);
    public const string TerminalForeground = nameof(TerminalForeground);
    public const string TerminalSelectionBackground = nameof(TerminalSelectionBackground);
    public const string ImageCanvasBackground = nameof(ImageCanvasBackground);
    public const string ImageCheckerLight = nameof(ImageCheckerLight);
    public const string ImageCheckerDark = nameof(ImageCheckerDark);
    public const string ImageOverlayBackground = nameof(ImageOverlayBackground);
    public const string ImageOverlayForeground = nameof(ImageOverlayForeground);
    public const string ImageViewerBackground = nameof(ImageViewerBackground);
    public const string ImageOverlayButtonBackground = nameof(ImageOverlayButtonBackground);
    public const string DebugBreakpointForeground = nameof(DebugBreakpointForeground);
    public const string DebugExecutionForeground = nameof(DebugExecutionForeground);
    public const string DebugExecutionBorder = nameof(DebugExecutionBorder);
    public const string DebugExecutionBackground = nameof(DebugExecutionBackground);
    public const string ValidationErrorForeground = nameof(ValidationErrorForeground);
    public const string ReferenceDefinitionForeground = nameof(ReferenceDefinitionForeground);
    public const string ReferenceImplementationForeground = nameof(ReferenceImplementationForeground);
    public const string ReferenceReadForeground = nameof(ReferenceReadForeground);
    public const string TerminalAnsi0 = nameof(TerminalAnsi0);
    public const string TerminalAnsi1 = nameof(TerminalAnsi1);
    public const string TerminalAnsi2 = nameof(TerminalAnsi2);
    public const string TerminalAnsi3 = nameof(TerminalAnsi3);
    public const string TerminalAnsi4 = nameof(TerminalAnsi4);
    public const string TerminalAnsi5 = nameof(TerminalAnsi5);
    public const string TerminalAnsi6 = nameof(TerminalAnsi6);
    public const string TerminalAnsi7 = nameof(TerminalAnsi7);
    public const string TerminalAnsi8 = nameof(TerminalAnsi8);
    public const string TerminalAnsi9 = nameof(TerminalAnsi9);
    public const string TerminalAnsi10 = nameof(TerminalAnsi10);
    public const string TerminalAnsi11 = nameof(TerminalAnsi11);
    public const string TerminalAnsi12 = nameof(TerminalAnsi12);
    public const string TerminalAnsi13 = nameof(TerminalAnsi13);
    public const string TerminalAnsi14 = nameof(TerminalAnsi14);
    public const string TerminalAnsi15 = nameof(TerminalAnsi15);
}
