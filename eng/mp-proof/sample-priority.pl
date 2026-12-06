#!/usr/bin/perl
# THROWAWAY (mp-proof): every 0.5 s, the wall time (ms) and each test, Denice and Chromium process's scheduling
# priority, nice, state, CPU and command (macOS ps). Usage: sample-priority.pl <out-file>
use strict; use warnings; use Time::HiRes qw(time sleep);
open(my $out, '>>', $ARGV[0]) or die "$ARGV[0]: $!";
$| = 1; select((select($out), $| = 1)[0]);
while (1) {
  my $t = int(time * 1000);
  for my $line (`ps -axo pid=,ppid=,pri=,nice=,stat=,%cpu=,command=`) {
    next unless $line =~ /Denice\.CrossPlatform\.Tests|Denice Helper|testhost|dotnet test/;
    next if $line =~ /sample-priority|grep/;
    chomp $line; $line =~ s/^\s+//;
    my @f = split(/\s+/, $line, 7);
    my ($type) = $f[6] =~ /--type=(\S+)/; my ($sub) = $f[6] =~ /--utility-sub-type=(\S+)/;
    my $kind = $f[6] =~ /Denice Helper/ ? 'helper:' . ($type // 'none') . ($sub ? ":$sub" : '') : ($f[6] =~ /Denice\.CrossPlatform\.Tests\.app/ ? 'denice-fixture(browser+main)' : 'test-host');
    $f[6] = $kind;
    print $out join("\t", $t, @f), "\n";
  }
  sleep 0.5;
}
