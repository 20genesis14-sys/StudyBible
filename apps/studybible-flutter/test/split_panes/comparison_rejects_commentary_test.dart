import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/state.dart';
import 'package:studybible/workspace/reader_workspace.dart';
import 'package:studybible/workspace/workspace_model.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('Comparison rejects a remembered commentary as translation', (
    tester,
  ) async {
    await bootReader(tester, const Size(1400, 1000));
    expect(installedModules.containsKey('comm-henry'), isTrue);
    workspace.go(
      const Location.verse(
        moduleId: 'russyn',
        book: 'GEN',
        chapter: 1,
        pane: {'cmp': 'comm-henry'},
      ),
    );
    await settle(tester);
    await tester.tap(find.byIcon(Icons.dashboard_customize));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    await tester.tap(find.text('Сравнение'));
    await tester.pump();
    await settle(tester);
    expect(bodies(), findsNWidgets(2));
    final saved = decodeWorkspace(settings.workspaceJson!);
    final second = saved!.panes[1].source;
    expect(second, isNot('comm-henry'));
    final doc = await tester.runAsync(() => loadModule(second));
    expect(doc!.kind, anyOf('', 'bible'));
  }, skip: !hasSb);
}
