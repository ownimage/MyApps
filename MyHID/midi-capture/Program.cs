using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.Midi;

namespace MIDI_Capture
{
    class Program
    {
        static void Main(string[] args)
        {
            // Parse command line arguments
            string filterDevice = null;
            
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--filter" && i + 1 < args.Length)
                {
                    filterDevice = args[i + 1];
                    i++; // Skip next argument as it's consumed
                }
            }

            try
            {
                ListMidiDevices();

                if (!string.IsNullOrEmpty(filterDevice))
                {
                    CaptureMidiEvents(filterDevice);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error: {ex.Message}");
            }
        }

        static void ListMidiDevices()
        {
            Console.WriteLine("Available MIDI devices:");
            Console.WriteLine("=======================");

            // List MIDI input devices
            int inputDeviceCount = MidiIn.NumberOfDevices;
            if (inputDeviceCount == 0)
            {
                Console.WriteLine("No MIDI input devices found.");
            }
            else
            {
                for (int i = 0; i < inputDeviceCount; i++)
                {
                    var deviceInfo = MidiIn.DeviceInfo(i);
                    Console.WriteLine($"Input Device {i}: {deviceInfo.Name}");
                }
            }

            // List MIDI output devices
            int outputDeviceCount = MidiOut.NumberOfDevices;
            if (outputDeviceCount == 0)
            {
                Console.WriteLine("No MIDI output devices found.");
            }
            else
            {
                Console.WriteLine("\nOutput Devices:");
                for (int i = 0; i < outputDeviceCount; i++)
                {
                    var deviceInfo = MidiOut.DeviceInfo(i);
                    Console.WriteLine($"Output Device {i}: {deviceInfo.Name}");
                }
            }
            
            Console.WriteLine();
        }

        static void CaptureMidiEvents(string deviceName)
        {
            Console.WriteLine($"\nCapturing MIDI events from device: '{deviceName}'");
            Console.WriteLine("Press Ctrl+C to stop...");

            int deviceIndex = -1;
            
            // Find the matching input device
            for (int i = 0; i < MidiIn.NumberOfDevices; i++)
            {
                var deviceInfo = MidiIn.DeviceInfo(i);
                if (deviceInfo.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    deviceIndex = i;
                    break;
                }
            }

            if (deviceIndex == -1)
            {
                Console.WriteLine($"Device '{deviceName}' not found.");
                return;
            }

            using (var midiIn = new MidiIn(deviceIndex, OnMidiEventReceived))
            {
                midiIn.Start();
                
                // Keep the application running
                try
                {
                    Console.CancelKeyPress += (sender, e) => 
                    {
                        midiIn.Stop();
                        Console.WriteLine("\nStopped capturing MIDI events.");
                    };
                    
                    // Wait until Ctrl+C is pressed
                    System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error during capture: {ex.Message}");
                }
            }
        }

        static void OnMidiEventReceived(object sender, MidiInMessageEventArgs e)
        {
            var message = e.MidiEvent;
            
            string eventType = GetEventTypeString(message);
            string noteName = "";
            string velocity = "";
            string data1 = "";
            string data2 = "";

            switch (message.Command)
            {
                case MidiCommand.NoteOff:
                    noteName = NoteNumberToName(message.Data1);
                    velocity = message.Data2.ToString();
                    Console.WriteLine($"Note Off: {noteName} ({message.Data1}) Velocity: {velocity}");
                    break;
                case MidiCommand.NoteOn:
                    noteName = NoteNumberToName(message.Data1);
                    velocity = message.Data2.ToString();
                    if (message.Data2 == 0)
                    {
                        Console.WriteLine($"Note Off: {noteName} ({message.Data1}) Velocity: {velocity}");
                    }
                    else
                    {
                        Console.WriteLine($"Note On: {noteName} ({message.Data1}) Velocity: {velocity}");
                    }
                    break;
                case MidiCommand.KeyAfterTouch:
                    noteName = NoteNumberToName(message.Data1);
                    velocity = message.Data2.ToString();
                    Console.WriteLine($"Key After Touch: {noteName} ({message.Data1}) Value: {velocity}");
                    break;
                case MidiCommand.ControlChange:
                    var controllerName = GetControllerName(message.Data1);
                    data1 = message.Data1.ToString();
                    data2 = message.Data2.ToString();
                    Console.WriteLine($"Control Change: {controllerName} ({data1}) Value: {data2}");
                    break;
                case MidiCommand.ProgramChange:
                    data1 = message.Data1.ToString();
                    Console.WriteLine($"Program Change: Program {data1}");
                    break;
                case MidiCommand.ChannelAfterTouch:
                    data1 = message.Data1.ToString();
                    Console.WriteLine($"Channel After Touch: Value {data1}");
                    break;
                case MidiCommand.PitchBend:
                    var bendValue = (message.Data2 << 7 | message.Data1) - 8192;
                    Console.WriteLine($"Pitch Bend: Value {bendValue}");
                    break;
                default:
                    Console.WriteLine($"{eventType}: Data1={message.Data1}, Data2={message.Data2}");
                    break;
            }
        }

        static string GetEventTypeString(MidiEvent message)
        {
            return message.Command switch
            {
                MidiCommand.NoteOff => "Note Off",
                MidiCommand.NoteOn => "Note On",
                MidiCommand.KeyAfterTouch => "Key After Touch",
                MidiCommand.ControlChange => "Control Change",
                MidiCommand.ProgramChange => "Program Change",
                MidiCommand.ChannelAfterTouch => "Channel After Touch",
                MidiCommand.PitchBend => "Pitch Bend",
                _ => message.Command.ToString()
            };
        }

        static string NoteNumberToName(int noteNumber)
        {
            var notes = new[]
            {
                "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"
            };

            int octave = (noteNumber / 12) - 1;
            int noteIndex = noteNumber % 12;
            
            if (octave < 0)
            {
                return $"{notes[noteIndex]}{octave}";
            }
            
            return $"{notes[noteIndex]}{octave}";
        }

        static string GetControllerName(int controllerNumber)
        {
            return controllerNumber switch
            {
                0 => "Bank Select (MSB)",
                1 => "Modulation Wheel (MSB)",
                2 => "Breath Controller (MSB)",
                4 => "Foot Pedal (MSB)",
                5 => "Portamento Time (MSB)",
                6 => "Data Entry (MSB)",
                7 => "Volume (MSB)",
                8 => "Balance (MSB)",
                10 => "Pan Position (MSB)",
                11 => "Expression (MSB)",
                12 => "Effect Control 1 (MSB)",
                13 => "Effect Control 2 (MSB)",
                16 => "General Purpose Slider 1",
                17 => "General Purpose Slider 2",
                18 => "General Purpose Slider 3",
                19 => "General Purpose Slider 4",
                32 => "Bank Select (LSB)",
                33 => "Modulation Wheel (LSB)",
                34 => "Breath Controller (LSB)",
                36 => "Foot Pedal (LSB)",
                37 => "Portamento Time (LSB)",
                38 => "Data Entry (LSB)",
                39 => "Volume (LSB)",
                40 => "Balance (LSB)",
                42 => "Pan Position (LSB)",
                43 => "Expression (LSB)",
                44 => "Effect Control 1 (LSB)",
                45 => "Effect Control 2 (LSB)",
                64 => "Sustain Pedal",
                65 => "Portamento",
                66 => "Sostenuto",
                67 => "Soft Pedal",
                68 => "Legato Footswitch",
                69 => "Hold 2",
                70 => "Sound Controller 1",
                71 => "Sound Controller 2", 
                72 => "Sound Controller 3",
                73 => "Sound Controller 4",
                74 => "Sound Controller 5",
                75 => "Sound Controller 6",
                76 => "Sound Controller 7",
                77 => "Sound Controller 8",
                78 => "Sound Controller 9",
                79 => "Sound Controller 10",
                80 => "General Purpose Button 1",
                81 => "General Purpose Button 2",
                82 => "General Purpose Button 3",
                83 => "General Purpose Button 4",
                91 => "Effects 1",
                92 => "Effects 2", 
                93 => "Effects 3",
                94 => "Effects 4",
                95 => "Effects 5",
                120 => "All Sound Off",
                121 => "Reset All Controllers",
                122 => "Local Control",
                123 => "All Notes Off",
                124 => "Omni Mode Off",
                125 => "Omni Mode On",
                126 => "Mono Mode On",
                127 => "Poly Mode On",
                _ => $"Controller {controllerNumber}"
            };
        }
    }
}