use bullet::{
    game::inputs::Chess768,
    nn::optimiser::AdamW,
    trainer::{
        save::SavedFormat,
        schedule::{TrainingSchedule, TrainingSteps, lr, wdl},
        settings::LocalSettings,
    },
    value::{ValueTrainerBuilder, loader::DirectSequentialDataLoader},
};

use crate::net::{HIDDEN_SIZE, INPUT_COUNT, QA, QB, SCALE};

const CHECKPOINT_DIRECTORY: &str = "artifacts/nnue/checkpoints";

pub fn run(data: &str, id: &str, superbatches: usize, lr_step: usize) {
    let mut trainer = ValueTrainerBuilder::default()
        .dual_perspective()
        .optimiser(AdamW)
        .inputs(Chess768)
        .save_format(&[
            SavedFormat::id("l0w").round().quantise::<i16>(QA),
            SavedFormat::id("l0b").round().quantise::<i16>(QA),
            SavedFormat::id("l1w").round().quantise::<i16>(QB),
            SavedFormat::id("l1b").round().quantise::<i16>(QA * QB),
        ])
        .loss_fn(|output, target| output.sigmoid().squared_error(target))
        .build(|builder, stm_inputs, ntm_inputs| {
            let l0 = builder.new_affine("l0", INPUT_COUNT, HIDDEN_SIZE);
            let l1 = builder.new_affine("l1", 2 * HIDDEN_SIZE, 1);
            let stm_hidden = l0.forward(stm_inputs).screlu();
            let ntm_hidden = l0.forward(ntm_inputs).screlu();
            l1.forward(stm_hidden.concat(ntm_hidden))
        });

    let schedule = TrainingSchedule {
        net_id: id.to_string(),
        eval_scale: SCALE as f32,
        steps: TrainingSteps {
            batch_size: 16_384,
            batches_per_superbatch: 6104,
            start_superbatch: 1,
            end_superbatch: superbatches,
        },
        wdl_scheduler: wdl::ConstantWDL { value: 0.75 },
        lr_scheduler: lr::StepLR {
            start: 0.001,
            gamma: 0.1,
            step: lr_step,
        },
        save_rate: 10,
    };

    std::fs::create_dir_all(CHECKPOINT_DIRECTORY).expect("create checkpoint directory");
    let settings = LocalSettings {
        threads: 4,
        test_set: None,
        output_directory: CHECKPOINT_DIRECTORY,
        batch_queue_size: 64,
    };

    trainer.run(
        &schedule,
        &settings,
        &DirectSequentialDataLoader::new(&[data]),
    );
}
